using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using LightCalcs.Domain;

namespace LightCalcs.Revit
{
    /// <summary>
    /// Persists the user's horizontal rotation correction for each luminaire in Revit ExtensibleStorage so that
    /// rotations set in the plan viewer survive document save/reload, plugin restarts and moving the luminaire.
    ///
    /// The correction is stored in degrees relative to the family's own facing (see
    /// <see cref="LuminaireInstance.AimOffsetDeg"/>): a luminaire moved to another wall turns with its family
    /// and keeps the correction.
    /// </summary>
    public static class LuminaireRotationStorage
    {
        // Stable GUID — never change after first deployment to a project.
        // (Deliberately regenerated for LightCalcs so it and SoundCalcs never read or delete each other's data.)
        static readonly Guid   SchemaGuid = new Guid("27DC2EC2-FF95-40EA-A0A8-D99E9DF553FD");
        const string SchemaName = "LightCalcsLuminaireRotation";
        const string FieldName  = "RotationOffsetDeg";

        static Schema GetOrCreateSchema()
        {
            Schema existing = Schema.Lookup(SchemaGuid);
            if (existing != null) return existing;

            var builder = new SchemaBuilder(SchemaGuid);
            builder.SetSchemaName(SchemaName);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            // Floating-point fields need a spec; values are set and read in degrees
            builder.AddSimpleField(FieldName, typeof(double)).SetSpec(SpecTypeId.Angle);
            return builder.Finish();
        }

        /// <summary>
        /// Store the correction that aims the luminaire at <paramref name="aimDeg"/> (absolute, degrees) in a
        /// new transaction. Must be called on the Revit API thread inside an active document context.
        /// Returns false (with the reason) when it could not be stored: read-only document, element missing,
        /// borrowed by someone else in a workshared model, or the transaction failed.
        /// </summary>
        public static bool Write(Document doc, int elementId, double aimDeg, out string error)
        {
            error = null;
            if (doc.IsReadOnly) { error = "the document is read-only"; return false; }
            Element elem = doc.GetElement(RevitCompat.ToElementId(elementId));
            if (elem == null) { error = "the luminaire is not in the model"; return false; }
            if (doc.IsWorkshared &&
                WorksharingUtils.GetCheckoutStatus(doc, elem.Id) == CheckoutStatus.OwnedByOtherUser)
            {
                error = "the luminaire is borrowed by another user";
                return false;
            }

            double? modelAim = ModelAimDeg(elem);
            Schema schema  = GetOrCreateSchema();
            Entity entity  = new Entity(schema);
            entity.Set(FieldName, LuminaireAim.OffsetFor(aimDeg, modelAim), UnitTypeId.Degrees);

            using (var tx = new Transaction(doc, "Set Luminaire Rotation"))
            {
                tx.Start();
                elem.SetEntity(entity);
                if (tx.Commit() != TransactionStatus.Committed) { error = "the change could not be saved"; return false; }
            }
            return true;
        }

        /// <summary>
        /// Try to read the stored aim correction from the given element, relative to
        /// <paramref name="modelAimDeg"/> (the family's current horizontal facing; kept for the caller's signature).
        /// Returns false when no aim has been stored.
        /// </summary>
        public static bool TryReadOffset(Element elem, double? modelAimDeg, out double offsetDeg)
        {
            offsetDeg = 0;

            Schema schema = Schema.Lookup(SchemaGuid);
            Entity entity = schema != null ? elem.GetEntity(schema) : null;
            if (entity != null && entity.IsValid())
            {
                offsetDeg = entity.Get<double>(FieldName, UnitTypeId.Degrees);
                return true;
            }

            return false;
        }

        /// <summary>Horizontal facing of the family in degrees, or null when it faces up or down.</summary>
        public static double? ModelAimDeg(Element elem)
        {
            if (!(elem is FamilyInstance fi)) return null;
            return LuminaireAim.HorizontalAngleDeg(UnitConversion.DirectionToVec3(fi.FacingOrientation));
        }
    }
}
