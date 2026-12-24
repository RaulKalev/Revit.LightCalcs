using System;
using System.Collections.Generic;
using System.Linq;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.IO;
using LightCalcs.Report;
using Xunit;

namespace LightCalcs.Tests
{
    public class SafetyEquipmentTests
    {
        const string CallPoint = "EN_ATS-Käsiteadusti_v01 : Sise, Pindpaigaldus", Extinguisher = "Tulekustuti : 6 kg";
        static readonly List<SafetyFamily> Families = new List<SafetyFamily> { new SafetyFamily { TypeKey = CallPoint, Name = "Käsiteadusti" }, new SafetyFamily { TypeKey = Extinguisher, Name = "Kustuti" } };

        /// <summary>A room of 6 x 4 m with its floor at 3 m.</summary>
        static RoomPolygon Room(double x = 0, double floor = 3) => new RoomPolygon
        {
            Name = "Room", FloorElevationM = floor, Vertices = { new Vec2(x, 0), new Vec2(x + 6, 0), new Vec2(x + 6, 4), new Vec2(x, 4) }
        };

        static SafetyDevice Box(string key, double x0, double y0, double x1, double y1, double z, Vec2 front, string type = CallPoint) => new SafetyDevice
        {
            Key = key, TypeKey = type, Centre = new Vec3((x0 + x1) / 2, (y0 + y1) / 2, z), Front = front,
            Outline = { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) }
        };

        static SafetyFollowResult Follow(IEnumerable<CalculationZone> zones, params SafetyDevice[] devices) =>
            SafetyEquipment.Follow(zones, new[] { Room() }, null, Families, devices);

        static CalculationZone One(params SafetyDevice[] devices) => Assert.Single(Follow(new CalculationZone[0], devices).Zones);

        static void Near(double x, double y, Vec2 p) => Assert.True(Vec2.Distance(new Vec2(x, y), p) < 1e-6, $"({x}, {y}) expected, {p} found");

        [Theory]
        [InlineData(0, 1)]                 // the family faces into the room
        [InlineData(0, -1)]                // or is drawn the other way round
        [InlineData(1, 0)]                 // or sideways
        [InlineData(0, 0)]                 // or does not say
        public void The_point_is_in_the_middle_of_the_front_facing_into_the_room(double fx, double fy)
        {
            CalculationZone z = One(Box("7", 2, 0, 2.1, 0.05, 4.4, new Vec2(fx, fy)));
            Assert.Equal(ZoneKind.Equipment, z.Kind);
            Assert.Equal("Käsiteadusti 1", z.Name);
            Assert.Equal(1.4, z.HeightM, 6);
            Assert.True(z.HeightFromModel);
            Near(2.05, 0.05, z.CentreLine[0]);
            ZonePointSet p = ZoneGeometry.Points(z, new[] { Room() });
            Assert.Equal(4.4, Assert.Single(p.Points).Position.Z, 6);
            Assert.Equal(1, p.Normal.Value.Y, 6);
            Assert.Equal(0, p.OutsideCount);
        }

        [Fact]
        public void One_set_into_the_wall_still_has_its_point_in_front_of_it()
        {
            Near(2.3, 0.01, One(Box("7", 2, -0.2, 2.6, 0, 4, new Vec2(0, 1))).CentreLine[0]);
            Near(2.3, 0.02, One(Box("7", 2, -0.2, 2.6, 0.02, 4, new Vec2(0, 1))).CentreLine[0]);
        }

        [Fact]
        public void In_a_corner_the_familys_axis_chooses_the_wall()
        {
            SafetyDevice Corner(Vec2 front) => Box("7", 0, 0, 0.2, 0.2, 3.8, front);
            Near(0.2, 0.1, One(Corner(new Vec2(1, 0))).CentreLine[0]);
            Near(0.1, 0.2, One(Corner(new Vec2(0, 1))).CentreLine[0]);
            Near(0.1, 0.2, One(Corner(new Vec2(0, -1))).CentreLine[0]);
        }

        [Fact]
        public void Away_from_walls_the_family_says_where_it_faces()
        {
            CalculationZone z = One(Box("7", 3, 2, 3.2, 2.2, 3.8, new Vec2(-1, 0)));
            Near(3, 2.1, z.CentreLine[0]);
            Assert.Empty(Follow(new CalculationZone[0], Box("7", 3, 2, 3.2, 2.2, 3.8, new Vec2(0, 0))).Zones);
        }

        [Theory]
        [InlineData(1.9, 2.05, 1)]
        [InlineData(1.75, 1.95, -1)]
        public void On_a_wall_inside_the_boundary_it_faces_away_from_that_wall(double y0, double y1, int side)
        {
            // The wall is 0.1 m thick around y = 1.95 or 2; the piece hangs on one of its sides
            double middle = side > 0 ? y0 - 0.05 : y1 + 0.05;
            var wall = new WallSegment2D { Start = new Vec2(0, middle), End = new Vec2(6, middle), ThicknessM = 0.1 };
            CalculationZone z = Assert.Single(SafetyEquipment.Follow(new CalculationZone[0], new[] { Room() }, new[] { wall }, Families, new[] { Box("7", 3, y0, 3.1, y1, 4.4, new Vec2(1, 0)) }).Zones);
            Near(3.05, side > 0 ? y1 : y0, z.CentreLine[0]);
            Assert.Equal(side, Math.Sign(z.CentreLine[1].Y - z.CentreLine[0].Y));
        }

        [Fact]
        public void Only_pieces_in_the_rooms_storey_and_on_its_side_of_the_wall_count()
        {
            var f = new Vec2(0, 1);
            Assert.Empty(Follow(new CalculationZone[0],
                Box("1", 2, -0.15, 2.1, -0.1, 4.4, f),          // on the other side of a 0.1 m wall
                Box("2", 2, 0, 2.1, 0.05, 1.4, f),              // the storey below
                Box("3", 2, 0, 2.1, 0.05, 7.4, f),              // the storey above
                Box("4", 8, 0, 8.1, 0.05, 4.4, f)).Zones);
            Assert.Empty(SafetyEquipment.Follow(new CalculationZone[0], new[] { Room() }, null, Families, new[] { Box("1", 2, 0, 2.1, 0.05, 4.4, f) }, (p, floor) => true).Zones);
        }

        [Fact]
        public void The_same_piece_in_a_link_counts_once()
        {
            var f = new Vec2(0, 1);
            CalculationZone z = One(Box("link|9", 2, 0, 2.1, 0.05, 4.4, f), Box("7", 2.01, 0, 2.11, 0.05, 4.4, f));
            Assert.Equal("7", z.ModelKey);
            Assert.Equal(2, Follow(new CalculationZone[0], Box("8", 2, 0, 2.1, 0.05, 4.4, f), Box("7", 2, 0, 2.1, 0.05, 4.45, f)).Added);
        }

        [Fact]
        public void The_zones_follow_the_model_and_the_users_own_stay()
        {
            var f = new Vec2(0, 1);
            var own = new CalculationZone { Name = "Käsiteadusti 1", Kind = ZoneKind.Place, CentreLine = { new Vec2(1, 1) } };
            SafetyFollowResult first = Follow(new[] { own }, Box("7", 2, 0, 2.1, 0.05, 4.4, f), Box("8", 3, 0, 3.1, 0.05, 4.4, f), Box("9", 4, 0, 4.2, 0.2, 3.9, f, Extinguisher));
            Assert.Equal(new[] { "Käsiteadusti 1", "Käsiteadusti 2", "Käsiteadusti 3", "Kustuti 1" }, first.Zones.Select(z => z.Name));
            Assert.Equal(3, first.Added);

            first.Zones[1].Name = "At the door";
            string id = first.Zones[1].Id;
            SafetyFollowResult next = Follow(first.Zones, Box("7", 2.5, 0, 2.6, 0.05, 4.4, f), Box("9", 4, 0, 4.2, 0.2, 3.9, f, Extinguisher));
            Assert.Equal((0, 1, 1), (next.Added, next.Moved, next.Removed));
            Assert.Equal(new[] { "Käsiteadusti 1", "At the door", "Kustuti 1" }, next.Zones.Select(z => z.Name));
            Assert.Equal(id, next.Zones[1].Id);
            Near(2.55, 0.05, next.Zones[1].CentreLine[0]);
            Near(2.05, 0.05, first.Zones[1].CentreLine[0]);         // the zones given are not changed
            Assert.False(Follow(next.Zones, Box("7", 2.5, 0, 2.6, 0.05, 4.4, f), Box("9", 4, 0, 4.2, 0.2, 3.9, f, Extinguisher)).HasChanges);
        }

        [Fact]
        public void A_link_that_is_not_loaded_keeps_its_pieces_until_the_type_is_unmarked()
        {
            List<CalculationZone> zones = Follow(new CalculationZone[0], Box("link|7", 2, 0, 2.1, 0.05, 4.4, new Vec2(0, 1))).Zones;
            SafetyFollowResult kept = SafetyEquipment.Follow(zones, new[] { Room() }, null, Families, new SafetyDevice[0], null, new[] { "link" });
            Assert.Equal((1, 1, false), (kept.Count, kept.NotLoaded, kept.HasChanges));
            Assert.Empty(SafetyEquipment.Follow(zones, new[] { Room() }, null, new SafetyFamily[0], new SafetyDevice[0], null, new[] { "link" }).Zones);
        }

        [Fact]
        public void A_renamed_family_renames_only_the_names_it_gave()
        {
            var devices = new[] { Box("7", 2, 0, 2.1, 0.05, 4.4, new Vec2(0, 1)), Box("8", 3, 0, 3.1, 0.05, 4.4, new Vec2(0, 1)) };
            List<CalculationZone> zones = Follow(new CalculationZone[0], devices).Zones;
            zones[0].Name = "Main door";
            var renamed = new[] { new SafetyFamily { TypeKey = CallPoint, Name = "Teatenupp" } };
            Assert.Equal(new[] { "Main door", "Teatenupp 1" }, SafetyEquipment.Follow(zones, new[] { Room() }, null, renamed, devices, null, null, Families).Zones.Select(z => z.Name));
        }

        [Fact]
        public void A_height_the_model_does_not_give_is_the_users()
        {
            var flat = new SafetyDevice { Key = "7", TypeKey = CallPoint, Centre = new Vec3(2, 0, 3), Front = new Vec2(0, 1) };
            CalculationZone z = One(flat);
            Assert.False(z.HeightFromModel);
            Assert.False(ZoneGeometry.IsComplete(z));
            z.HeightM = 1.2;
            flat.Centre = new Vec3(2.5, 0, 3);
            CalculationZone moved = Assert.Single(Follow(new[] { z }, flat).Zones);
            Assert.Equal(1.2, moved.HeightM);
            Near(2.5, 0.01, moved.CentreLine[0]);
        }

        [Theory]
        [InlineData("EN_ATS-Käsiteadusti_v01 : Sise, Pindpaigaldus", "Käsiteadusti")]
        [InlineData("EN_ATS-Nupp2 : Pind", "Nupp")]
        [InlineData("Fire Extinguisher : 6 kg", "Fire Extinguisher")]
        [InlineData("M_Fire Hydrant Cabinet : A", "M Fire Hydrant Cabinet")]
        public void A_family_gives_a_readable_name(string key, string name) => Assert.Equal(name, SafetyEquipment.NameFor(key));

        [Fact]
        public void Likely_types_are_told_by_their_name()
        {
            Assert.All(new[] { CallPoint, Extinguisher, "EN_ATS-Nupp2 : Pind", "Fire Hose Reel : A", "Esmaabikapp : 1" }, k => Assert.True(SafetyEquipment.LooksLikeIt(k), k));
            Assert.All(new[] { "EN_ATS-Optiline-suitsuandur_v01 : valge", "Pistikupesa_x1 : SÜVIS", "EN_LPS-Kaardilugeja : A" }, k => Assert.False(SafetyEquipment.LooksLikeIt(k), k));
        }

        [Fact]
        public void The_marked_types_and_their_zones_are_stored_with_the_project()
        {
            var project = new LightCalcsProject { ProjectKey = "p", SafetyFamilies = Families.Concat(new[] { new SafetyFamily { TypeKey = CallPoint }, new SafetyFamily() }).ToList() };
            project.Areas.Add(new AnalysisArea { Zones = Follow(new CalculationZone[0], Box("link|7", 2, 0, 2.1, 0.05, 4.4, new Vec2(0, 1))).Zones });
            LightCalcsProject read = ProjectStore.Deserialize(ProjectStore.Serialize(project));
            read.Normalise();
            Assert.Equal(new[] { "Käsiteadusti", "Kustuti" }, read.SafetyFamilies.Select(f => f.Name));
            CalculationZone z = Assert.Single(read.Areas[0].Zones);
            Assert.Equal(("link|7", CallPoint, true), (z.ModelKey, z.ModelType, z.HeightFromModel));
        }

        [Fact]
        public void Equipment_from_the_model_does_not_make_a_room_an_emergency_one()
        {
            var area = new AnalysisArea { Zones = Follow(new CalculationZone[0], Box("7", 2, 0, 2.1, 0.05, 4.4, new Vec2(0, 1))).Zones };
            area.SwitchTo(CalculationMode.Normal);
            Assert.Null(area.Other);
            area.SwitchTo(CalculationMode.Emergency);
            area.Zones.Add(new CalculationZone { Kind = ZoneKind.OpenArea, Outline = Room().Vertices });
            area.SwitchTo(CalculationMode.Normal);
            Assert.NotNull(area.Other);
        }
    }
}
