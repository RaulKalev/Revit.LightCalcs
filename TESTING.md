# Testing LightCalcs without Revit

Everything here runs headless on Linux or Windows with only the .NET 8 SDK. No Revit, no WPF window, no clicks.

```bash
scripts/selftest.sh              # all layers below; output in harness-output/ (and the Estonian report run in harness-output-et/)
```

| Layer | Command | What it proves |
|---|---|---|
| Unit tests | `dotnet test LightCalcs.Tests` | Result model and engine seam, heatmap colour mapping and grid geometry, job-input helpers, room detection, IFC walls, projects, report, photometric data and the lighting seams |
| XAML checks | `python3 scripts/xamlcheck.py` | The XAML is not compiled on Linux, so this checks what would otherwise fail inside Revit: resource keys (and StaticResource order), styles on the right element types, event handlers and `x:Name` fields, binding paths, both palettes plus high contrast defining every key. It writes the icon names to `LightCalcs.CompileCheck/XamlIcons.g.cs`, which the compile check then builds against `PackIconKind` |
| Text checks | `python3 scripts/textcheck.py` | Every text of the window has an Estonian one, the places `{0}` match, and no XAML text was left out of the translation |
| Compile check | `dotnet build LightCalcs.CompileCheck -p:EnableWindowsTargeting=true` | All plugin C# (Revit + WPF code included) compiles for net48 **and** net8.0-windows, using NuGet reference assemblies; XAML-generated members are stubbed in `XamlStubs.cs` |
| Graphics card test | Windows only: build the plugin, then `dotnet run -c Release --project LightCalcs.ViewStress -- cardtest window.png` | Runs the window's graphics card test without Revit (`Rendering/CardTest.cs`), prints its log and saves how the window looks. `--cardtest <cycles.exe>` in the harness runs only the test itself |
| 3D view, opened and closed | Windows only: build the plugin, then `dotnet run -c Release --project LightCalcs.ViewStress -- dispose 100` | Opens and closes a small window with the Direct3D view 100 times without Revit and prints memory, handles and processor time. They must stay level. `leak` instead of `dispose` shows what happens when the view is not disposed |
| Scenario harness | `dotnet run -c Release --project LightCalcs.Harness -- --out harness-output --report`, then again with `--out harness-output-et --report-lang et` | Whole scenes go through the real pipeline: job built like `MainViewModel`, filled with a labelled synthetic field through `JobRunner.Compute`, drawn by the same `HeatmapMath` code as the viewer and the Revit renderer. Results are checked against geometry and rendering invariants, and PNGs are written. With `--report`, each scenario's PDF report is built and painted by the plugin's own report code |

## The harness

`LightCalcs.Harness` compiles the Revit-free plugin sources directly (`Domain/`, `Compute/`, `Visualization/HeatmapMath.cs`, `Report/`). Nothing is re-implemented, so a test result is a statement about plugin code.

The `direct_*` scenarios run the plugin's own engine on the test model's computed photometry (`LightCalcs.Tests/Data/LC-TEST-A.ldt` and `-B.ldt`, 100 lm, no real luminaire) and compare it with values from a separate script. The other scenarios test the drawing and bookkeeping: the harness builds each scene through `JobInputBuilder` exactly as the plugin does and fills it with the harness-only `SyntheticFieldEngine` (`LightCalcs.Harness/SyntheticFieldEngine.cs`, never compiled into the plugin). It writes closed-form fields of `ResultQuantity.SyntheticTest`: a gradient with bumps, a constant field (the flat-range rule) and a gradient with missing (NaN) points. These values mean nothing, and every PNG legend and every report page says **SYNTHETIC TEST DATA – NOT A LIGHTING RESULT**.

For every scenario it writes, under `harness-output/`:

- `report.md` has a summary table plus per-scenario checks (✅ pass, ⚠️ warn, ❌ fail) and the images inline. `summary.json` has the same data in machine-readable form.
- `<scenario>/viewer_<quantity>_isolines.png`, `_colours.png` and `_values.png` show the plan viewer's three pictures, drawn by its own painter (`PlanPainter`) with the colour scale under them; `_dark.png` and `_dark_empty.png` show the value chart and the plan without results on dark paper.
- `<scenario>/revit_SyntheticTest.png` shows what `FilledRegionRenderer` creates in the plan view: the merged rectangles per colour band, with the panel legend and the zones on top. `revit_zones.png` (scenarios with zones) is *Draw zones only*. Letter widths are estimated, so look at the labels in Revit too.
- `<scenario>/scene_*.png` (scenarios of the plugin's own engine) are the 3D view: from above and inside, as it looks and in false colours, drawn by the plugin's `SceneRenderer`. `scene_furnished_*.png` have a made-up desk, door and window in them; the `_card.png` beside each is what the window's graphics card gets (`SceneGeometry`), drawn by a plain rasteriser in the harness.
- `<scenario>/input.json` and `output.json` hold the exact job input and (synthetic) results.
- With `--report` (or `--report-lang et` for Estonian, `--report-quantities TEST` to choose the table and CSV quantities): `<scenario>/report.pdf` and `<scenario>/report_pNN.png` (every page at 110 dpi, to look at), plus `report_all.pdf` and `report_all_summary.csv` with every scenario as an area of one project.

- With `--cycles <path to cycles.exe>`: the photorealistic picture's light (`CyclesChecks.cs`) in the scenarios of the plugin's own engine, compared pixel by pixel with the calculation. Middle difference under 2 %, 90 % of the pixels under 8 %. It needs the Cycles program (docs/roadmap.md), so `selftest.sh` does not run it. It also writes `photo_inside.png` and `photo_over.png`, the made-up furnished room: look at them beside `scene_furnished_inside.png` and `scene_furnished_over.png`, the same things must be in the same places. Revit's own materials and textures are not covered; look at them in Revit.

The exit code is 0 when there are no failures. Warnings are allowed.

`scripts/selftest.sh` runs the harness twice: as above into `harness-output/`, and with `--report-lang et` (Estonian report text, notice and legends) into `harness-output-et/`. Both must be all green.

### Checks

Generic checks run on every scenario with results:

- One result per receiver, in order; one value per quantity; values finite or missing (NaN), never infinite; summaries count only the finite values; synthetic data labelled in every legend.
- **Viewer:** every receiver with a value lies on its room's surface in the colour of its value, and has its number in the value chart. Isolines lie at their value. Points without a value stay empty.
- **Revit:** filled-region strips tile every drawn receiver cell exactly once (the total area equals N·spacing²), and each strip has the band of the receivers under it. Legend bands are contiguous, highest first, and span the rendered min/max.

- **3D view** (real engine): the floor's values against the engine run on other floor points, no gaps in closed rooms, the rooms fill the picture and are not cut off, the point under the cursor is the one drawn there, the calculation surface has the calculated values. With furniture: a luminaire that is not calculated is drawn faint, no value changes, the walls are open at the door and the window, and the graphics card's triangles give the processor's picture (under 3 % of the pixels differ). Direct3D itself, the speed and the reading from Revit have to be looked at in Revit.

Built-in scenarios (`--list`):

| Scenario | Expectation |
|---|---|
| `no_results` | A luminaire without a photometric file: the run fails with the type's name and gives zero results, and the Run checklist blocks. `UnavailableEngine`: `EngineUnavailable`, zero results, and the checklist blocks first with the reason |
| `direct_corridor` | Real engine: an L-shaped corridor with two luminaires; lowest, highest and four single values within 0.5 % of the reference, one of them in the shadow of the inner corner |
| `direct_escape_route` | Real engine: the same corridor with two escape routes and an open area; the lowest value on each evaluated part and on the centre line, the maintenance factor, the points lit by one luminaire only, two places and two pieces of equipment (by hand calculation) and the EN 1838 verdicts against a separate script |
| `direct_safety_equipment` | Real engine: an extinguisher and call points read from families in the same corridor; the illuminance in the middle of each front against hand calculations, the verdicts, and a piece of the storey above left out |
| `direct_model_rooms` | Real engine: three rooms as read from Revit in one area (the corridor, a lobby with a column, a niche behind a room separation line): the corridor gives the values it has when drawn with lines, names are kept, no points between rooms or in the column, one shared grid, light passes the separation line |
| `direct_glare` | Real engine: two enclosed corridors as escape routes, two luminaires each; the second fails only because one luminaire is over the glare limit. Lowest, highest and one-luminaire-out values against a separate script |
| `direct_stairs` | Real engine: a stair with a landing (18 treads) judged on its treads and shading itself, and a calculation surface at 0.75 m. Values against `scripts/stairs_reference.py` |
| `normal_stairs` | The same stair in normal lighting: judged beside the floor, with a surface without and one with required values |
| `direct_asymmetric` | Real engine: one asymmetric luminaire; brightest to the east (C0), then north, south and west, within 0.5 % of the reference |
| `normal_office` | Real engine, normal lighting: a 6 × 4 m room with two test luminaires; illuminance and UGR at four points against `scripts/room_reference.py`, and the verdict on the required values |
| `normal_joined_rooms` | Real engine, normal lighting: two Revit rooms joined by a room separation line; light passes and is reflected between them as in the L-shaped room they form together |
| `exterior_car_park` | Real engine, outdoor lighting: a car park with a building, posts and a luminaire on the facade; illuminance and RG at six points and the average against `scripts/exterior_reference.py`, the light upwards against its closed form, and the verdict |
| `normal_task_areas` | Real engine, normal lighting: the room of `normal_office` judged on two desks, the 0.5 m around them and the background area, the cylindrical illuminance, the walls and the ceiling, against `scripts/room_reference.py areas` |
| `two_rooms` | A partition splits the boundary into 80 m² and 48 m² rooms; every grid point in its room; ceiling height from the ceiling element; 1.2 m and 0.7 m door gaps merge the rooms; rotated 30° the same rooms |
| `aimed_elements` | Wall-mounted elements face along their aim and follow a rotation; ceiling elements always face down; only ceiling elements set the ceiling height |
| `wall_types` | The neutral wall-type catalog; "Open (No Wall)" lines neither enclose nor bound the area; a low partition does not split a room, a full-height line of any other type does; a constant field widens the colour range |
| `l_shape` | L-shaped walls: the boundary is their outline (the notch has no points); grid points keep the boundary offset; points without a value are left out of the colours, the range, the Revit strips and the statistics |
| `ifc_walls` | The `two_rooms` plan as linked-IFC wall shapes (walls run to the outer face, an L-shaped element, a partition cut at the faces): rebuilt wall lines lie on the true centerlines with the right thickness, corners and junctions close, the same two rooms result; the walls written as an IFC file in a rotated, moved frame are read and fitted back exactly |

**Fail** means a broken invariant or a clear bug. **Warn** is available for deviations that need an engineering decision rather than an automatic fix.

`RoomDetectorTests.cs` covers room detection: any wall direction and project coordinates, corners that stop short or overshoot, door gaps, a free-standing closet (a hole in the room around it), shared walls drawn twice, double walls, L-shaped rooms and boundaries, the open area with the rooms cut out, the receiver offset from slanted edges.

### Your own scenes

```bash
# write a template, edit walls/elements, run it
dotnet run --project LightCalcs.Harness -- --example-spec my_room.json
dotnet run --project LightCalcs.Harness -- --spec my_room.json --modes TEST

# replay a job the plugin ran in Revit: calculated again when its photometric files are on this machine, else with a
# synthetic field
dotnet run --project LightCalcs.Harness -- --job "%AppData%\RK Tools\LightCalcs\jobs\job_20260101_120000_input.json"
```

A spec describes what you set up in the plugin UI. Walls are detail lines with a wall type key (`solid`, `glazing`, `door`, `partition`, `open`) and a height, and if you leave out `Boundary` it is the walls' outline or the convex hull of their ends, as *Select Boundary* does. Luminaires have a position, a height above the level, a facing (rotation) and a mounting (ceiling or wall). You also set grid spacing, calculation height, boundary offset and the synthetic field.

### Report checks

With `--report`, every scenario also checks its report:

- each result carries its receiver's room, and the room statistics count every receiver once (these two run without `--report` too);
- the plan figures use the viewer's colours;
- there is a value chart per room and quantity, listing every point of the room with one min and (unless the room is flat) one max;
- the criteria (minimum, average and max : min on the synthetic quantity, with made-up targets) judge every room with elements, and rooms without elements are not assessed;
- the synthetic-data notice, in the report's language, is in the title, every page header (on its own line, never shortened), the cover and every plan legend, and (when `pdftotext` is installed) in the PDF text of every page; CSV files of synthetic data start with a `# …` notice line;
- every heading is placed on a page, in order; the file is a PDF; and its text holds every room name, so the text is real text.

The same area is also written room by room (`rooms.pdf`, `rooms_pNN.png`, with a made-up logo and picture): every room has its pages, headings are placed in order, and synthetic data is labelled on every page. `RoomReportTests.cs` covers the UGR table, luminaire arrangement, working plane, page options and stored settings.

`ReportBuilderTests.cs`, `RoomStatisticsTests.cs`, `HeatmapContourTests.cs` and `ProjectStoreTests.cs` cover the same code in unit tests: criteria with point coverage and rooms without elements, area and room selection, sections and languages, CSV in the locale's separators, room layers and value charts, contour lines (straight, closed, stopping at grid gaps), the bilinear page bitmap, project files (round trip, file names, unreadable files), the area fingerprint and result status. `SettingsStoreTests.cs` pins the wall-type round trip. `ResultModelTests.cs` checks that only the plugin's lighting engines produce a real quantity, how `JobRunner` checks and normalises an engine's output (with small fake engines: null output, wrong result count or order, wrong value count, unknown quantity, infinities, summaries, warnings), the job input's mode and zones, and that the plugin's load paths refuse synthetic and foreign outputs. `ZoneTests.cs` covers escape routes and open areas: where their points are (bands, bends, borders, columns), the engine and the maintenance factor on them, the EN 1838 verdict, the checklist and the report; the harness scenario `direct_escape_route` checks them against a separate script. `LightingSeamTests.cs` covers the extension points for the lighting work: `PhotometricData` shape checks and the reader registry, the luminaire type's photometric file reference, `JobInputBuilder.BuildSource`, calculation zones and mode (defaults, round trip, copies, tolerant loading, fingerprint), and a hand-written illuminance fixture (test project only) going through `HeatmapMath`, the room statistics, the criteria and the report in lx.

`RoomLuminairesTests.cs` covers which luminaires belong to the ticked rooms, one light file per type across areas and none from another project, types left out, and open areas that follow their room.

`SafetyEquipmentTests.cs` covers equipment read from families: which way the front faces (family drawn the wrong way round, corners, both sides of a wall, set into a wall), storeys, the same piece in two models, following the model, renaming, links that are not loaded and what is stored. Reading the families themselves needs Revit.

`DirectIlluminanceTests.cs` checks the engine: inverse square and cosine, a Lambertian source, superposition, a long luminaire against its closed form, both ways of turning the light, wall-mounted luminaires, wall heights and kinds, other levels, missing photometry, the 16 DIALux evo values for a uniform 1000 cd source (within 0.5 %, DIALux shows three digits) and the test model's reference values.

`LightingSwitchTests.cs` covers an area with both lightings: what each keeps when the switch is used, what outdates which result, project files, duplicates and the report's names.

`RoomLightingTests.cs` checks the normal lighting engine: an evenly lit room against 1 / (1 - reflectance), the light exchange between surfaces against its closed form, all of the luminaires' light taken up by the surfaces, no reflection giving exactly the direct light, emergency lighting ignoring the reflectances, UGR of a small luminaire, and four rooms against `scripts/room_reference.py` (illuminance, its reflected part and UGR). That script is a path tracer that shares no code with the plugin; it needs numpy and only has to run again when a scene changes.

`NormalLightingTests.cs` covers what surrounds it: the comparison with the required values and when there is no verdict, rounding, the grid spacing advice, storing and the fingerprint, the checklist, colours and the report in both languages. `LC-TEST-C.ies` is computed test photometry (1000 cd × cos γ), not a real luminaire.

`StairAndSurfaceTests.cs` covers treads read from faces, drawn outlines, a stair's points and shade, and the verdicts (or none) of stairs and calculation surfaces.

`TaskAreaTests.cs` covers the room types, the points and outlines of task areas, their verdict and that of their surroundings and background areas, walls and ceiling, the report and the automation. `RoomLightingTests.cs` compares the calculated values with `scripts/room_reference.py areas` (a minute or two; `areas 200000` takes 10 s).

`ExteriorLightingTests.cs` covers outdoor areas: RG and the light upwards against hand calculations, tilt and lamp posts, a tilted luminaire on a facade, buildings cut out, the two lightings of an area, the required values and verdict, the checklist (also in Estonian), the report and the automation.

`LightSceneTests.cs` covers the luminaire groups and light scenes: a mixed scene against a calculation with dimmed luminaires, full light staying as it was with groups, what changed groups need, storing and the 3D scene. The harness scenario `normal_light_scenes` does the comparison in a meeting room and puts three scenes in the report.

`EnergyTests.cs` covers the yearly energy: the formulas and factors against values worked out by hand, what must be missing for no result, scenes, storing and the report chapter. The harness scenario `normal_light_scenes` checks one room by hand.

`TypeLightFileTests.cs` covers the light file on a family type: its path from the linked folder on, which file wins, what differs from the model, and that the shared parameters keep their GUIDs, names and kinds.

`PhotometricFileTests.cs` covers the IES and EULUMDAT readers: files written from a known intensity function in every symmetry and read back at every angle, factors and units, damaged files, and the flux against closed forms. `LuminaireLibraryTests.cs` covers the linked folder: subfolders, files that cannot be used, identical copies, changed files, the search and the data sheet.

### Adding a built-in scenario

Add a method to `LightCalcs.Harness/Scenarios.cs` that returns a `Scenario` with a `ScenarioSpec` and a `Checks` lambda, then list it in `BuiltInScenarios.All()`. Check what the plugin code makes of the scene (rooms, points, walls, drawing, report), derived independently of the code under test.

## Shared code

The viewer (`UI/PlanViewerControl.xaml.cs`), `Visualization/FilledRegionRenderer.cs` and the report's plan figures (`Report/PlanFigureBuilder.cs`) take their colour range, band assignment, grid placement, strip merging and contour lines from `Visualization/HeatmapMath.cs`. The report dialog's preview, the PDF and the harness PNGs are painted by the same `Report/Pdf/SkiaReportPainter.cs`. `MainViewModel` builds jobs through `Domain/JobInputBuilder.cs`. Keep new rendering or job-building logic in those Revit-free classes so the harness keeps covering it.
