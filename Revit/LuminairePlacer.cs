using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Visualization;

namespace LightCalcs.Revit
{
    /// <summary>Luminaires of one type to place in the model.</summary>
    public class LuminairePlacement
    {
        public int TypeId { get; set; }
        public List<Vec2> At { get; set; } = new List<Vec2>();

        /// <summary>Elevation of the insertion points and of the room's floor and level, metres, in the model's coordinates.</summary>
        public double ElevationM { get; set; }
        public double FloorM { get; set; }
        public double LevelM { get; set; }

        /// <summary>Turn in plan, degrees counter-clockwise from the way the family is drawn.</summary>
        public double RotationDeg { get; set; }

        /// <summary>Element ids of the open model's luminaires that go when the new ones come.</summary>
        public List<int> Replaced { get; set; } = new List<int>();
    }

    /// <summary>Why luminaires cannot be placed, in words for the user.</summary>
    public class PlacingRefusedException : Exception
    {
        public PlacingRefusedException(string message) : base(message) { }
    }

    /// <summary>
    /// Places luminaires in the open model as the family allows it: on a level, on the ceiling (also one of a linked model), or in a
    /// ceiling of the open model. All of them or none, in one transaction. Call on the Revit API thread.
    /// </summary>
    public partial class LuminairePlacer
    {
        /// <summary>A ceiling is looked for this far below and above the wanted height, metres.</summary>
        public const double CeilingWithinM = 0.1;

        private static readonly BuiltInCategory[] CeilingLike =
        {
            BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_GenericModel
        };

        private readonly Document _doc;
        private readonly View _like;

        /// <param name="like">The view whose phase the ceilings are looked for in; may be null.</param>
        public LuminairePlacer(Document doc, View like) { _doc = doc; _like = like; }

        /// <summary>Places the luminaires and returns their element ids.</summary>
        public List<int> Place(LuminairePlacement wanted)
        {
            List<int> placed = null;
            InTransaction("LightCalcs: Place luminaires", tx =>
            {
                placed = Create(wanted).Select(f => RevitCompat.GetIdValue(f.Id)).ToList();
                foreach (int id in wanted.Replaced)
                    if (_doc.GetElement(RevitCompat.ToElementId(id)) != null) _doc.Delete(RevitCompat.ToElementId(id));
                ZoneRenderer.Commit(tx);
            });
            return placed;
        }

        /// <summary>
        /// Places one luminaire, reads it as a calculation would and takes it back: tells how far the type hangs down and whether it can
        /// be placed there at all. The model is as before.
        /// </summary>
        public LuminaireInstance Try(LuminairePlacement wanted)
        {
            LuminaireInstance read = null;
            InTransaction("LightCalcs: Try a luminaire", tx =>
            {
                read = Read(Create(wanted)).Values.First();
                tx.RollBack();
            });
            return read;
        }

        /// <summary>Deletes placed luminaires that are still in the model; returns how many.</summary>
        public int Remove(IEnumerable<int> ids)
        {
            int removed = 0;
            InTransaction("LightCalcs: Remove placed luminaires", tx =>
            {
                foreach (ElementId id in ids.Select(RevitCompat.ToElementId))
                    if (_doc.GetElement(id) is FamilyInstance) { _doc.Delete(id); removed++; }
                ZoneRenderer.Commit(tx);
            });
            return removed;
        }

        private void InTransaction(string name, Action<Transaction> action)
        {
            if (_doc.IsReadOnly) throw new PlacingRefusedException("The model is read-only.");
            if (_doc.IsModifiable) throw new PlacingRefusedException("Revit is in the middle of a change. Finish it first.");
            using (var tx = new Transaction(_doc, name))
            {
                tx.Start();
                try { action(tx); }
                finally { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); }
            }
        }

        private const string NoPoint = "Revit gives no insertion point for this family, so it cannot be calculated.";

        private Dictionary<int, LuminaireInstance> Read(IReadOnlyCollection<FamilyInstance> made)
        {
            var read = new RevitDataCollector(_doc).CollectLuminairesById(made.Select(f => LuminaireKeys.Of("", RevitCompat.GetIdValue(f.Id))), "", out _).ToDictionary(l => l.ElementId);
            return read.Count == made.Count ? read : throw new PlacingRefusedException(NoPoint);
        }

        private List<FamilyInstance> Create(LuminairePlacement wanted)
        {
            if (!(_doc.GetElement(RevitCompat.ToElementId(wanted.TypeId)) is FamilySymbol symbol))
                throw new PlacingRefusedException("The luminaire type is not in the model any more. Read the types again.");
            if (!symbol.IsActive) symbol.Activate();
            double z = UnitConversion.MToFt(wanted.ElevationM);
            Level level;
            using (var collector = new FilteredElementCollector(_doc))
                level = collector.OfClass(typeof(Level)).Cast<Level>().OrderBy(l => Math.Abs(l.ProjectElevation - UnitConversion.MToFt(wanted.LevelM))).FirstOrDefault();
            if (level == null) throw new PlacingRefusedException("The model has no level.");

            var made = new List<FamilyInstance>();
            FamilyPlacementType kind = symbol.Family.FamilyPlacementType;
            if (kind == FamilyPlacementType.OneLevelBased)
            {
                foreach (Vec2 p in wanted.At)
                    made.Add(_doc.Create.NewFamilyInstance(Point(p, z - level.ProjectElevation), symbol, level, StructuralType.NonStructural));
            }
            else if (kind == FamilyPlacementType.WorkPlaneBased || (kind == FamilyPlacementType.OneLevelBasedHosted && IsCeilingHosted(symbol.Family)))
            {
                bool onFace = kind == FamilyPlacementType.WorkPlaneBased;
                View3D view = TemporaryView();
                double turn = wanted.RotationDeg * Math.PI / 180;
                var x = new XYZ(Math.Cos(turn), Math.Sin(turn), 0);
                using (var rays = new ReferenceIntersector(view) { TargetType = FindReferenceTarget.Face, FindReferencesInRevitLinks = true })
                    foreach (Vec2 p in wanted.At)
                    {
                        double below = z - UnitConversion.MToFt(CeilingWithinM);
                        Reference face = Ceiling(rays, Point(p, below), 2 * CeilingWithinM, out double at) ?? throw NoCeiling(rays, p, wanted);
                        XYZ point = Point(p, below + at);
                        if (onFace) made.Add(OnFace(face, point, x, symbol));
                        else if (face.LinkedElementId != ElementId.InvalidElementId)
                            throw new PlacingRefusedException("This family goes into a ceiling of the open model, and here the ceiling is in a linked model. Use a face-based or level-based family.");
                        else made.Add(_doc.Create.NewFamilyInstance(point, symbol, _doc.GetElement(face.ElementId), level, StructuralType.NonStructural));
                    }
                _doc.Delete(view.Id);
            }
            else throw new PlacingRefusedException($"A family of the kind '{kind}' cannot be placed from here. Use one that stands on a level or on a ceiling.");

            // Where the family came to stand and which way it looks is read as the calculation reads it, and put right
            _doc.Regenerate();
            foreach (FamilyInstance f in made.Where(f => kind == FamilyPlacementType.WorkPlaneBased && StandsOnTop(f))) f.IsWorkPlaneFlipped = !f.IsWorkPlaneFlipped;
            foreach (FamilyInstance f in made)
            {
                var place = (f.Location as LocationPoint)?.Point ?? throw new PlacingRefusedException(NoPoint);
                if (kind == FamilyPlacementType.OneLevelBased && Math.Abs(z - place.Z) > 1e-4) ElementTransformUtils.MoveElement(_doc, f.Id, new XYZ(0, 0, z - place.Z));
            }
            _doc.Regenerate();
            Dictionary<int, LuminaireInstance> read = Read(made);
            foreach (FamilyInstance f in made)
            {
                double? now = JobInputBuilder.BuildSource(read[RevitCompat.GetIdValue(f.Id)], null, "").RotationDeg;
                double turn = now == null ? 0 : LuminaireAim.Normalize(wanted.RotationDeg + 90 - now.Value);
                if (Math.Abs(turn) < 0.01) continue;
                XYZ place = ((LocationPoint)f.Location).Point;
                using (Line axis = Line.CreateBound(place, place + XYZ.BasisZ)) ElementTransformUtils.RotateElement(_doc, f.Id, axis, turn * Math.PI / 180);
            }
            _doc.Regenerate();
            return made;
        }

        /// <summary>
        /// Whether a luminaire put on a ceiling's face looks up from it. The face of a ceiling without a thickness ("Basic Ceiling") looks
        /// up also when it is found from below. A family that stays vertical on any face hangs down as it is.
        /// </summary>
        private static bool StandsOnTop(FamilyInstance f) =>
            f.CanFlipWorkPlane && f.GetTransform().BasisZ.Z > 0.5 && f.Symbol.Family.get_Parameter(BuiltInParameter.FAMILY_ALWAYS_VERTICAL)?.AsInteger() != 1;

        private static XYZ Point(Vec2 p, double zFt) => new XYZ(UnitConversion.MToFt(p.X), UnitConversion.MToFt(p.Y), zFt);

        private static bool IsCeilingHosted(Family family) => family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR)?.AsInteger() == 3;

        private FamilyInstance OnFace(Reference face, XYZ point, XYZ x, FamilySymbol symbol)
        {
            try { return _doc.Create.NewFamilyInstance(face, point, x, symbol); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) when (face.LinkedElementId != ElementId.InvalidElementId && _doc.GetElement(face.ElementId) is RevitLinkInstance)
            {
                // Some links take only a reference made from the link's own face
                return _doc.Create.NewFamilyInstance(face.CreateReferenceInLink().CreateLinkReference((RevitLinkInstance)_doc.GetElement(face.ElementId)), point, x, symbol);
            }
        }

        /// <summary>
        /// The nearest ceiling above a point, within a distance in metres; <paramref name="distanceFt"/> tells how far. Where a linked model
        /// has the same ceiling as the open one, the open model's: only that can hold a ceiling-hosted family.
        /// </summary>
        private Reference Ceiling(ReferenceIntersector rays, XYZ from, double withinM, out double distanceFt)
        {
            List<ReferenceWithContext> hits = rays.Find(from, XYZ.BasisZ)
                .Where(h => h.Proximity >= 0 && h.Proximity <= UnitConversion.MToFt(withinM) && CeilingLike.Any(c => (int)c == CategoryOf(h.GetReference())))
                .OrderBy(h => h.Proximity).ToList();
            ReferenceWithContext hit = hits.FirstOrDefault(h => h.Proximity < hits[0].Proximity + UnitConversion.MToFt(0.001) && h.GetReference().LinkedElementId == ElementId.InvalidElementId)
                                       ?? hits.FirstOrDefault();
            distanceFt = hit?.Proximity ?? 0;
            return hit?.GetReference();
        }

        private int CategoryOf(Reference r)
        {
            Element e = _doc.GetElement(r.ElementId);
            if (e is RevitLinkInstance link) e = link.GetLinkDocument()?.GetElement(r.LinkedElementId);
            return e?.Category == null ? 0 : RevitCompat.GetIdValue(e.Category.Id);
        }

        private PlacingRefusedException NoCeiling(ReferenceIntersector rays, Vec2 p, LuminairePlacement wanted)
        {
            string M(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture) + " m";
            string text = $"This family is placed on a ceiling, and there is none {M(wanted.ElevationM - wanted.FloorM)} above the floor";
            // Above the furniture, up to the next storeys
            Reference above = Ceiling(rays, Point(p, UnitConversion.MToFt(wanted.FloorM + 1.5)), 15, out double at);
            return new PlacingRefusedException(above == null ? text + ", nor any above it."
                : text + $". The ceiling is at {M(1.5 + UnitConversion.FtToM(at))}: enter that as the mounting height.");
        }

        /// <summary>A 3D view that shows everything, for the rays; it goes before the transaction ends.</summary>
        private View3D TemporaryView()
        {
            ViewFamilyType type;
            using (var collector = new FilteredElementCollector(_doc))
                type = collector.OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional)
                       ?? throw new PlacingRefusedException("The model has no 3D view type, which is needed to find the ceiling.");
            View3D view = View3D.CreateIsometric(_doc, type.Id);
            view.ViewTemplateId = ElementId.InvalidElementId;
            foreach (BuiltInParameter p in new[] { BuiltInParameter.VIEW_PHASE, BuiltInParameter.VIEW_PHASE_FILTER })
            {
                ElementId id = _like?.get_Parameter(p)?.AsElementId();
                Parameter own = view.get_Parameter(p);
                if (id != null && id != ElementId.InvalidElementId && own != null && !own.IsReadOnly) own.Set(id);
            }
            _doc.Regenerate();
            return view;
        }
    }
}
