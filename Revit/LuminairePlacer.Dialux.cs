using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using LightCalcs.Dialux;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Visualization;

namespace LightCalcs.Revit
{
    /// <summary>What was made in the model of the changes that came from DIALux.</summary>
    public class DialuxApplied
    {
        /// <summary>The changes made, with the luminaire as it is now; null for a removed one.</summary>
        public Dictionary<DialuxChange, LuminaireInstance> Made { get; } = new Dictionary<DialuxChange, LuminaireInstance>();
        /// <summary>The changes that could not be made and why, in words for the user.</summary>
        public Dictionary<DialuxChange, string> Refused { get; } = new Dictionary<DialuxChange, string>();
    }

    // Changes made in DIALux, brought into the model.
    public partial class LuminairePlacer
    {
        /// <summary>
        /// Makes the changes in one transaction, so that one Undo takes them all back. One that Revit does not allow (a luminaire held by its host, in a
        /// group or pinned) is left as it was and the others are made.
        /// </summary>
        /// <param name="typeOf">Element id of the type for an added luminaire or one with another product.</param>
        /// <param name="mappings">The types' settings, for where their light is.</param>
        public DialuxApplied Apply(DialuxComparison comparison, IReadOnlyCollection<DialuxChange> changes, Func<DialuxChange, (int Id, string Key)> typeOf, IReadOnlyCollection<LuminaireTypeMapping> mappings)
        {
            var done = new DialuxApplied();
            var made = new Dictionary<DialuxChange, ElementId>();
            InTransaction("LightCalcs: Changes from DIALux", tx =>
            {
                // Removed ones last: a new one may be made like one of them
                foreach (DialuxChange c in changes.OrderBy(c => c.Kind == DialuxChangeKind.Removed))
                    using (var step = new SubTransaction(_doc))
                    {
                        step.Start();
                        try
                        {
                            made[c] = c.Kind == DialuxChangeKind.Added ? Add(comparison, c, typeOf(c), mappings) : Change(c, c.IsOtherProduct ? typeOf(c).Id : 0);
                            step.Commit();
                        }
                        catch (Exception e) when (e is PlacingRefusedException || e is Autodesk.Revit.Exceptions.ApplicationException)
                        {
                            made.Remove(c);
                            if (step.GetStatus() == TransactionStatus.Started) step.RollBack();
                            done.Refused[c] = e is PlacingRefusedException ? e.Message : "Revit does not allow it: " + e.Message;
                            FileLogger.Log($"DIALux change '{c.Text}' of {c.Sent?.Key}: {e}");
                        }
                    }
                _doc.Regenerate();
                try { ZoneRenderer.Commit(tx); }
                catch (InvalidOperationException) { throw new PlacingRefusedException("Revit did not accept the changes, so none was made."); }
            });
            List<FamilyInstance> now = made.Values.Where(id => id != null).Select(id => _doc.GetElement(id)).OfType<FamilyInstance>().ToList();
            Dictionary<int, LuminaireInstance> read = Read(now);
            foreach (KeyValuePair<DialuxChange, ElementId> m in made)
                if (m.Value == null) done.Made[m.Key] = null;
                else if (read.TryGetValue(RevitCompat.GetIdValue(m.Value), out LuminaireInstance l)) done.Made[m.Key] = l;
            return done;
        }

        private FamilyInstance Find(string key)
        {
            if (!LuminaireKeys.TryParse(key, out string link, out int id) || link.Length > 0) throw new PlacingRefusedException("The luminaire is in a linked model. Change it there.");
            return _doc.GetElement(RevitCompat.ToElementId(id)) as FamilyInstance ?? throw new PlacingRefusedException("The luminaire is not in the model any more.");
        }

        private ElementId Change(DialuxChange c, int typeId)
        {
            FamilyInstance f = Find(c.Sent.Key);
            if (f.Pinned) throw new PlacingRefusedException("The luminaire is pinned.");
            if (c.Kind == DialuxChangeKind.Removed) { _doc.Delete(f.Id); return null; }
            if (typeId != 0 && RevitCompat.GetIdValue(f.GetTypeId()) != typeId)
            {
                ElementId other = f.ChangeTypeId(RevitCompat.ToElementId(typeId));
                if (other != null && other != ElementId.InvalidElementId) f = (FamilyInstance)_doc.GetElement(other);
                _doc.Regenerate();
            }
            MoveTo(f, c.Sent, c.MoveBy, c.TurnBy);
            return f.Id;
        }

        /// <summary>
        /// Puts a luminaire where the light of <paramref name="like"/> is <paramref name="by"/> from where it was sent, turned about its light. The light
        /// may be beside or below the insertion point, and that stays so.
        /// </summary>
        private void MoveTo(FamilyInstance f, SentLuminaire like, Vec3 by, double turnBy)
        {
            Vec3 arm = like.Insertion - like.Light;                      // up: the floor too, which does not turn
            double a = turnBy * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
            Vec3 to = like.Light + by + new Vec3(arm.X * cos - arm.Y * sin, arm.X * sin + arm.Y * cos, arm.Z);
            Vec3 now = PlaceOf(f);
            if ((to - now).Length > 1e-4) ElementTransformUtils.MoveElement(_doc, f.Id, new XYZ(UnitConversion.MToFt(to.X - now.X), UnitConversion.MToFt(to.Y - now.Y), UnitConversion.MToFt(to.Z - now.Z)));
            if (turnBy != 0 && like.FrontDeg != null)
            {
                _doc.Regenerate();
                double? front = DialuxComparison.FrontOf(Read(new[] { f }).Values.First());
                double turn = front == null ? 0 : LuminaireAim.Normalize(like.FrontDeg.Value + turnBy - front.Value);
                if (Math.Abs(turn) > 0.01) Turn(f, turn);
            }
            _doc.Regenerate();
            if ((PlaceOf(f) - to).Length > 0.005) throw new PlacingRefusedException("What the luminaire is attached to keeps it in its place.");
        }

        private void Turn(FamilyInstance f, double deg)
        {
            XYZ place = ((LocationPoint)f.Location).Point;
            using (Line axis = Line.CreateBound(place, place + XYZ.BasisZ)) ElementTransformUtils.RotateElement(_doc, f.Id, axis, deg * Math.PI / 180);
        }

        private static Vec3 PlaceOf(FamilyInstance f)
        {
            XYZ p = (f.Location as LocationPoint)?.Point ?? throw new PlacingRefusedException(NoPoint);
            return new Vec3(UnitConversion.FtToM(p.X), UnitConversion.FtToM(p.Y), UnitConversion.FtToM(p.Z));
        }

        /// <summary>A copy of a luminaire of the type that was sent, at best one at the same height; without one, a new luminaire.</summary>
        private ElementId Add(DialuxComparison comparison, DialuxChange c, (int Id, string Key) type, IReadOnlyCollection<LuminaireTypeMapping> mappings)
        {
            Vec2 shift = comparison.Sent.Shift;
            var light = new Vec3(c.Now.Light.X + shift.X, c.Now.Light.Y + shift.Y, c.Now.Light.Z);
            SentRoom room = comparison.RoomFor(c.Now);
            foreach (SentLuminaire like in comparison.Sent.Luminaires.Where(l => l.TypeKey == type.Key && LuminaireKeys.LinkOf(l.Key).Length == 0)
                         .OrderBy(l => Math.Round(Math.Abs(l.Light.Z - light.Z), 2)).ThenBy(l => (l.Light - light).Length))
            {
                if (!LuminaireKeys.TryParse(like.Key, out _, out int id) || !(_doc.GetElement(RevitCompat.ToElementId(id)) is FamilyInstance there) || there.GroupId != ElementId.InvalidElementId) continue;
                FamilyInstance copy = ElementTransformUtils.CopyElement(_doc, there.Id, new XYZ(UnitConversion.MToFt(light.X - like.Light.X), UnitConversion.MToFt(light.Y - like.Light.Y), 0))
                    .Select(i => _doc.GetElement(i)).OfType<FamilyInstance>().FirstOrDefault(f => f.GetTypeId() == there.GetTypeId()) ?? throw new PlacingRefusedException("Revit did not copy the luminaire.");
                _doc.Regenerate();
                double floors = room.FloorM - comparison.Sent.Rooms[like.Room].FloorM;
                MoveTo(copy, like, new Vec3(light.X - like.Light.X, light.Y - like.Light.Y, DialuxComparison.HeightDifference(c.Now, like) + floors), c.Now.TurnDeg == null ? 0 : LuminaireAim.Normalize(c.Now.TurnDeg.Value - like.TurnDeg));
                return copy.Id;
            }

            LuminaireTypeMapping mapping = mappings.FirstOrDefault(m => m.TypeKey == type.Key) ?? new LuminaireTypeMapping { TypeKey = type.Key };
            FamilyInstance made = Create(new LuminairePlacement
            {
                TypeId = type.Id, At = { new Vec2(light.X, light.Y) }, ElevationM = room.FloorM + light.Z, FloorM = room.FloorM, LevelM = room.LevelM,
                RotationDeg = LuminaireAim.Normalize((c.Now.TurnDeg ?? 0) - mapping.PhotometryTurnDeg)
            }).Single();
            // Its light hangs below or lies beside the insertion point; a family on a ceiling stays on it
            LuminaireInstance read = Read(new[] { made }).Values.First();
            Vec2 middle = LuminousFaces.Middle(LuminousFaces.Of(read, mapping));
            Vec3 off = new Vec3(light.X, light.Y, room.FloorM + light.Z) - JobInputBuilder.LightPosition(read, mapping) - new Vec3(middle.X, middle.Y, 0);
            bool standsOnLevel = made.Symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;
            var move = new XYZ(UnitConversion.MToFt(off.X), UnitConversion.MToFt(off.Y), standsOnLevel ? UnitConversion.MToFt(off.Z) : 0);
            if (move.GetLength() > 1e-3) ElementTransformUtils.MoveElement(_doc, made.Id, move);
            return made.Id;
        }
    }
}
