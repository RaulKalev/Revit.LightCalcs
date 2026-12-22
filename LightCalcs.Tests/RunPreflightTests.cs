using System.Collections.Generic;
using System.Linq;
using LightCalcs.Domain;
using Xunit;

namespace LightCalcs.Tests
{
    public class RunPreflightTests
    {
        static RoomPolygon Box(double x0, double y0, double x1, double y1, double floor = 0)
            => new RoomPolygon
            {
                Vertices = new List<Vec2> { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) },
                FloorElevationM = floor,
                Name = "Boundary"
            };

        static LuminaireInstance Luminaire(double x, double y, double z, string level = "Level 1", double levelElev = 0, string line = "")
            => new LuminaireInstance { Position = new Vec3(x, y, z), LevelName = level, LevelElevationM = levelElev, Group = line, BodyBelowM = 0 };

        static PreflightInput Valid()
        {
            var luminaires = new List<LuminaireInstance> { Luminaire(2, 2, 3), Luminaire(8, 6, 3) };
            return new PreflightInput
            {
                Boundary = new List<RoomPolygon> { Box(0, 0, 10, 8) },
                WallLineStyleCount = 2,
                Luminaires = luminaires,
                IncludedLuminaires = luminaires,
                ProjectKey = @"C:\p\a.rvt",
                LayoutProjectKey = @"C:\p\a.rvt",
                LuminairesProjectKey = @"C:\p\a.rvt"
            };
        }

        [Fact]
        public void ValidSetup_OnlyOkItems_AndCanRun()
        {
            var items = RunPreflight.Check(Valid());
            Assert.All(items, i => Assert.Equal(PreflightSeverity.Ok, i.Severity));
            Assert.True(RunPreflight.CanRun(items));
            Assert.Null(RunPreflight.BlockReason(items));
        }

        [Fact]
        public void MissingBoundaryAndLuminaires_Block_WithReason()
        {
            var items = RunPreflight.Check(new PreflightInput());
            Assert.False(RunPreflight.CanRun(items));
            Assert.Contains(items, i => i.IsBlocker && i.FixPage == "Model");
            Assert.Contains(items, i => i.IsBlocker && i.FixPage == "Luminaires");
            Assert.StartsWith("No room boundary", RunPreflight.BlockReason(items));
        }

        [Fact]
        public void MissingPhotometry_Blocks_AndNamesTheTypes()
        {
            var input = Valid();
            input.PhotometryProblems = new List<string> { "Exit : 3W: No photometric file is chosen.", "b", "c", "d" };
            var items = RunPreflight.Check(input);
            PreflightItem blocker = Assert.Single(items, i => i.IsBlocker);
            Assert.Equal("Luminaires", blocker.FixPage);
            Assert.StartsWith("4 luminaire types", blocker.Title);
            Assert.Contains("Exit : 3W", blocker.Detail);
            Assert.EndsWith("And 1 more.", blocker.Detail);
        }

        [Fact]
        public void UnavailableEngine_BlocksFirst_WithItsReason()
        {
            var input = Valid();
            input.EngineAvailable = false;
            input.EngineUnavailableReason = "The lighting calculation engine is not included in this version of LightCalcs.";
            var items = RunPreflight.Check(input);
            Assert.False(RunPreflight.CanRun(items));
            PreflightItem first = items[0];
            Assert.True(first.IsBlocker);
            Assert.Equal(RunPreflight.EngineUnavailableTitle, first.Title);
            Assert.Equal(input.EngineUnavailableReason, first.Detail);
            Assert.Null(first.FixPage);                              // nothing on another page fixes it
            Assert.Equal(RunPreflight.EngineUnavailableTitle + ". " + input.EngineUnavailableReason, RunPreflight.BlockReason(items));
            // The rest of the checklist is still shown (the setup can be prepared)
            Assert.Equal(RunPreflight.Check(Valid()).Count + 1, items.Count);

            input.EngineUnavailableReason = null;
            Assert.Equal("No calculation engine is available.", RunPreflight.Check(input)[0].Detail);
            Assert.True(new PreflightInput().EngineAvailable);       // available unless told otherwise
        }

        [Fact]
        public void GroupFilterWithNoLuminaires_Blocks()
        {
            var input = Valid();
            input.IncludedLuminaires = new List<LuminaireInstance>();
            input.GroupFilterName = "group B";
            var items = RunPreflight.Check(input);
            Assert.Contains(items, i => i.IsBlocker && i.Title == "No luminaires in group B" && i.Detail.Contains("group parameter"));
        }

        // The pages a checklist item can send the user to are LightCalcsPage member names (MainWindow parses them)
        [Fact]
        public void FixPages_AreKnownPageNames()
        {
            var pages = new[] { "Model", "Luminaires", "Grid" };
            var input = new PreflightInput { InvalidFieldCount = 1 };
            var all = RunPreflight.Check(input).Concat(RunPreflight.Check(Valid()));
            Assert.All(all.Where(i => i.FixPage != null), i => Assert.Contains(i.FixPage, pages));
            Assert.Contains(RunPreflight.Check(input), i => i.FixPage == "Luminaires");
        }

        // The 2026-09-22 job: a boundary saved at a 42.5 m floor with luminaires on a level at 45.85 m.
        [Fact]
        public void LuminairesOnAnotherLevel_Warn_WithTheLevelAndOffset()
        {
            var input = Valid();
            input.Boundary = new List<RoomPolygon> { Box(0, 0, 10, 8, floor: 42.5) };
            var s = new List<LuminaireInstance> { Luminaire(2, 2, 49.93, "3. korrus", 45.85), Luminaire(8, 6, 49.93, "3. korrus", 45.85) };
            input.Luminaires = s;
            input.IncludedLuminaires = s;
            var items = RunPreflight.Check(input);

            PreflightItem w = Assert.Single(items, i => i.IsWarning && i.Title.Contains("another level"));
            Assert.Contains("3. korrus", w.Detail);
            Assert.Matches(@"\+3[.,]35 m", w.Detail); // shown in the user's number format
            Assert.True(RunPreflight.CanRun(items)); // a warning, not a blocker
        }

        [Fact]
        public void BoundaryFromAnotherProject_Warns_UnknownOriginDoesNot()
        {
            var input = Valid();
            input.LayoutProjectKey = @"C:\p\other.rvt";
            input.LayoutProjectName = "other";
            Assert.Contains(RunPreflight.Check(input), i => i.IsWarning && i.Title == "Boundary is from another project");

            input.LayoutProjectKey = null; // settings saved before projects were recorded
            Assert.DoesNotContain(RunPreflight.Check(input), i => i.Title == "Boundary is from another project");
        }

        [Fact]
        public void LuminairesOutsideBoundary_AllVsSome()
        {
            var input = Valid();
            var far = new List<LuminaireInstance> { Luminaire(200, 200, 3), Luminaire(210, 200, 3) };
            input.Luminaires = far;
            input.IncludedLuminaires = far;
            Assert.Contains(RunPreflight.Check(input), i => i.Title == "No luminaire is inside the boundary");

            var mixed = new List<LuminaireInstance> { Luminaire(2, 2, 3), Luminaire(200, 200, 3) };
            input.Luminaires = mixed;
            input.IncludedLuminaires = mixed;
            Assert.Contains(RunPreflight.Check(input), i => i.Title == "1 of 2 luminaires are outside the boundary");
        }

        [Fact]
        public void WallMountedLuminaireOnTheOutline_CountsAsInside()
        {
            var boundary = new List<RoomPolygon> { Box(0, 0, 10, 8) };
            Assert.True(RunPreflight.IsInsideOrNear(boundary, new Vec3(10.3, 4, 2.2)));
            Assert.False(RunPreflight.IsInsideOrNear(boundary, new Vec3(11.0, 4, 2.2)));
        }

        [Fact]
        public void InvalidFields_Block()
        {
            var input = Valid();
            input.InvalidFieldCount = 2;
            var items = RunPreflight.Check(input);
            Assert.False(RunPreflight.CanRun(items));
            Assert.Contains(items, i => i.IsBlocker && i.FixPage == "Grid" && i.Detail.StartsWith("2 fields"));
        }

        [Fact]
        public void InvalidMaintenanceFactor_BlocksAndLeadsToZones()
        {
            var input = Valid();
            input.InvalidMaintenanceFactor = true;
            input.MaintenanceFactor = 1;     // the last valid one, still stored
            input.Zones.Add(new CalculationZone { Name = "Z", Kind = ZoneKind.OpenArea, Outline = input.Boundary[0].Vertices.ToList() });
            var items = RunPreflight.Check(input);
            Assert.False(RunPreflight.CanRun(items));
            Assert.Contains(items, i => i.IsBlocker && i.FixPage == "Zones");
            Assert.DoesNotContain(items, i => i.Title == "No maintenance factor" || i.Title == "Escape routes and open areas");
            Assert.DoesNotContain(items, i => i.FixPage == "Grid");
        }
    }
}
