# Architecture

How LightCalcs is put together today, and where each planned capability plugs in. Status: direct illuminance is calculated, escape routes and open areas are judged by EN 1838:2024; see [migration.md](migration.md) and [roadmap.md](roadmap.md).

## Folders and boundaries

| Folder / namespace | Content | Revit-free | WPF-free |
|---|---|---|---|
| `Revit/` | `RevitApiDispatcher`, `RevitDataCollector`, `RevitRoomReader`, `AreaModelReader` (an area's rooms and luminaires, for callers with or without the window), `LuminairePlacer` (places a chosen layout in the model, and makes the changes that came from DIALux), `ProjectModelStorage`, `LuminaireRotationStorage`, `RevitCompat`, `UnitConversion` | no | yes |
| `Commands/` | `LightCalcsCommand` (opens the window) | no | no |
| `Automation/` | `LightCalcsAutomation` (requests from the revit_mcp connector, no window), `AutomationProtocol`, `AutomationRunRequest`, `AutomationJob`, `AutomationResults`, `AutomationLightFile`, `AutomationTrial`, `AutomationReport`, `AutomationDrawing`, `AutomationZones` (its JSON, runs, results, light files, trial layouts, the PDF, the drawing in a view, escape routes and open areas), see [ai-automation-api.md](ai-automation-api.md) | all but `LightCalcsAutomation` | yes |
| `App.cs` | ribbon button, native Skia preload | no | yes |
| `Domain/` | job input/output, `ResultQuantity`/`QuantityRegistry`, areas, rooms, walls, grid, luminaires, `ModelRoom` (Revit Rooms as plain data), `RoomLuminaires` (which luminaires are in them), `RoomLayout` (luminaires in rows in a room, shared by the Layout page and the automation's trials), `JobInputBuilder`, `RunPreflight`, `CalculationZone`, `NormalLighting`, IFC wall reading | yes | yes |
| `Compute/` | `ICalculationEngine`, `JobRunner`, `LayoutSearch` (the fewest luminaires that meet a room's required values), `LightingEngine` (picks by mode), `DirectIlluminanceEngine`, `RoomLightingEngine` with `RoomRadiosity` and `GlareRating`, `ExteriorLightingEngine` with `OutdoorGlareRating`, `SurfaceSceneBuilder` (light on the surfaces for the 3D view), `UnavailableEngine` | yes | yes |
| `Rendering/` | photorealistic picture with the Cycles program: `PhotoModel`, `PhotoMaterials`, `CyclesScene`, `CyclesRunner`, `CardTest` (graphics card test), `PhotoPicture`, `PhotoRenderer`, `PhotoSettings` (per computer) | yes | yes |
| `Photometry/` | `PhotometricData`, `PhotometricFileReaders` with `IesReader` and `EulumdatReader`, `LightDistribution` (candela at any angle), `PhotometryLibrary` (cached files), `PhotometricFileStamp` | yes | yes |
| `Visualization/HeatmapMath.cs` | colour range, gradient, grid placement, strip merging, contour lines, legend bands | yes | yes |
| `Visualization/FalseColourScale.cs`, `PlanPicture.cs`, `StrokeFont.cs` | a result as DIALux evo shows it, for the plan viewer, the report and the 3D view: the fixed false colours, the values isolines are drawn at, and each room's surface with its bands, isolines and values | yes | yes |
| `Visualization/PlanPainter.cs`, `ColourBarPainter.cs` | draw them with SkiaSharp | yes | yes |
| `Visualization/Scene*.cs` | the 3D view: `SceneCamera`, `SceneFurnisher` (the model's furniture, doors and windows in the scene), `SceneShader` (colours), `SceneGeometry` (triangles for the graphics card), `SceneRenderer` (pictures on the processor) | yes | yes |
| `Visualization/ZoneDrawing.cs` | how zones, their labels and verdicts are drawn in a Revit plan: lines, markers, label places at the view's scale | yes | yes |
| `Visualization/FilledRegionRenderer.cs`, `ZoneRenderer.cs` | draw the strips as filled regions and the zones as detail lines, regions and text notes in a plan view | no | yes |
| `Report/` | `ReportBuilder` (two layouts: room by room, by area), `LuminaireArticle`, `RoomStatistics`, `CriteriaEvaluator`, `PlanFigureBuilder`, `ReportSettings`, `ReportText` (EN/ET), `ReportDocument` | yes | yes |
| `Dialux/` | the way to DIALux evo and back: `DialuxExport` (what was sent, kept with the project), `StfWriter`, `DialuxBoxes` (columns, furniture), `EvoProject` (reads a saved project, never writes one), `DialuxComparison` (what was changed there) | yes | yes |
| `Report/Pdf/` | `SkiaReportPainter`, `PdfReportWriter` (SkiaSharp) | yes (needs Skia) | yes |
| `IO/` | `ProjectStore`, `SettingsStore`, `JobSerializer`, `FileLogger` | yes | yes |
| `UI/` | `MainWindow`, `MainViewModel`, `DialuxWindow`, `SafetyWindow` (which families are safety equipment), `PlanViewerControl`, `SceneViewerControl` with `Direct3DView` (Direct3D 11), `ColourScaleBar` under both, `ReportWindow`, `LibraryWindow` (light files of a linked folder), themes, converters | no | no |

Side projects, not part of the plugin DLL (the main `LightCalcs.csproj` removes their folders):

| Project | What it compiles from the plugin | Purpose |
|---|---|---|
| `LightCalcs.Tests` (xunit) | `Domain/`, `Photometry/`, `Compute/`, `Visualization/HeatmapMath.cs`, `FalseColourScale.cs`, `PlanPicture.cs`, `StrokeFont.cs` and `Scene*.cs`, `Dialux/`, `Report/*.cs` (not `Report/Pdf`), `Automation/AutomationProtocol.cs`, and from `IO/` only `FileLogger`, `SettingsStore`, `ProjectStore`, `JobSerializer` | unit tests |
| `LightCalcs.Harness` | `Domain/`, `Photometry/`, `Compute/`, `HeatmapMath`, `Scene*.cs`, `Report/*.cs`, `Report/Pdf/*.cs`, `IO/FileLogger`, `IO/JobSerializer` | scenarios, PNGs, PDF reports, plus its own `SyntheticFieldEngine` |
| `LightCalcs.CompileCheck` | every plugin `.cs` (all of the above plus `Revit/`, `UI/`, `Commands/`, `App.cs`) against NuGet reference assemblies, with `XamlStubs.cs` and generated `XamlIcons.g.cs` | proves the Revit and WPF code compiles for net48 and net8.0-windows without Revit |
| `scripts/` | `selftest.sh` runs all layers (the harness in English and with the Estonian report); `xamlcheck.py` checks XAML | |

How "Revit-free" is enforced: the Tests and Harness projects compile those folders as plain source files and reference no Revit or WPF assemblies, so a stray `using Autodesk.Revit` or `System.Windows` in `Domain/`, `Compute/`, `Photometry/`, `Report/` or `HeatmapMath.cs` breaks their build. `Report/Pdf/` is Revit-free but is compiled only by the harness and the plugin, because it needs SkiaSharp. There is no analyzer rule beyond that. The practical rule: new code that does not need Revit or WPF goes in a Revit-free folder, so the harness covers it.

## Data flow

```
Revit model                                   user input (pages)
  |  picked luminaires, Rooms, lines, links,    |  wall types, mounting, grid values,
  |  IFC link walls, levels                     |  group parameter, boundary
  v                                             v
Revit/RevitDataCollector  --(on Revit thread, via RevitApiDispatcher)-->  plain data:
        LuminaireInstance, WallLineGroup, WallSegment2D, RoomPolygon, ...
                                  |
                      UI/ViewModels/MainViewModel (ApplyArea / CaptureArea; one AnalysisArea at a time)
                                  |
                      Domain/JobInputBuilder.FromArea  (sources, walls, rooms, receivers; from the area alone)
                                  v
                          CalculationJobInput
                                  |
                  Compute/JobRunner  (thread-pool task, cancel, progress, saves job JSON)
                                  v
                  ICalculationEngine.Compute   <-- JobRunner.DefaultEngine(): LightingEngine (emergency: direct light; normal: with reflections)
                                  v
                  JobRunner.Normalise  (checks count/order/values/quantities, infinities -> NaN, summaries)
                                  v
                          CalculationJobOutput  (Quantities, Results[].Values, Summaries, Status, Engine, Warnings)
                                  |
        +-------------------------+--------------------------+----------------------+
        v                         v                          v                      v
 UI/PlanViewerControl     Visualization/               Report/ReportBuilder   CSV (rooms, grid values)
 (HeatmapMath)            FilledRegionRenderer         -> Report/Pdf painter  (ReportBuilder.*Csv)
                          (HeatmapMath.PlanFilledRegions)  -> PDF, preview, harness PNGs
```

Every box that draws a value takes its unit, number format, colour range, legend, contour levels and categories from `QuantityRegistry` for the job's `ResultQuantity`.

### Threading

- The Revit API is used only on Revit's API thread. WPF code does that through `RevitApiDispatcher` (an `IExternalEventHandler` that runs queued `Action<UIApplication>`); transactions are opened inside those actions.
- Engines run on a thread-pool thread (`JobRunner.Start` uses `Task.Run`). They work only on `CalculationJobInput`, which is plain extracted data in project coordinates and metres. They must not touch the Revit API or WPF, and must keep no state between calls.
- `JobRunner.JobCompleted` fires on the thread pool; `MainViewModel` marshals to the UI dispatcher.
- `UI/ViewModels/MainViewModel.Automatic.cs` holds what happens without a button. `Revit/ModelWatcher.cs` listens to Revit's `DocumentChanged` and only says that something of interest changed; after a quiet moment the window reads the luminaires and rooms through `RevitApiDispatcher` and touches its lists only when `ModelSync.SameLuminaires` / `ModelRooms.AreSame` find a difference. An automatic calculation starts from `RefreshAreaItems` (every change ends in a save, which ends there) when the area's fingerprint no longer matches its results. It gives way: another change, area or lighting ends it, and `AutomaticRuns` keeps a stopped or failed one from starting again with the same inputs.
- Report building and PDF painting do not touch Revit; they run on background threads from the report dialog.

## Persistence map

| What | Where | Code |
|---|---|---|
| Areas of a project (boundary, walls, luminaires, grid settings, mode, zones, last result path and fingerprint) and report options | `%AppData%\RK Tools\LightCalcs\projects\<project>.json` | `IO/ProjectStore.cs`, `LightCalcsProject` in `Domain/AnalysisArea.cs` |
| What was sent to DIALux: rooms, luminaires and where they were (the last five of each area) | in the project's file above, `LightCalcsProject.DialuxExports`; loading a copy from the model that has none keeps them | `Dialux/DialuxExport.cs` |
| Family types marked as safety equipment, with their names | in the project's file above, `LightCalcsProject.SafetyFamilies`; their pieces are zones of the areas (`CalculationZone.ModelKey`) | `Domain/SafetyEquipment.cs`, read by `AreaModelReader.SafetyZones` |
| Copy of the areas inside the Revit model | DataStorage element, schema `LightCalcsProjectAreas` (GUID in `Revit/ProjectModelStorage.cs`) | `Store in model` / `Load from model` buttons |
| Luminaire rotation correction | per-element Extensible Storage, schema `LightCalcsLuminaireRotation` | `Revit/LuminaireRotationStorage.cs` |
| Light file, turn and product data of a luminaire type | shared type parameters `LightCalcs_…` in the model (GUIDs in `Report/TypeParameters.cs`, never change) | `Revit/TypeParameterStorage.cs`, `Domain/TypeLightFile.cs` |
| User settings, linked light file folder and luminaire type library (mounting everywhere, light file only in the project it was chosen in) | `%AppData%\RK Tools\LightCalcs\settings.json` | `IO/SettingsStore.cs` |
| Job input and output (results) | `%AppData%\RK Tools\LightCalcs\jobs\` | `IO/JobSerializer.cs`; results are not stored in the model |
| Window state, theme, language, changed shortcuts, last page | `%LocalAppData%\RK Tools\LightCalcs\ui.json` | `UI/Themes/ThemeManager.cs` |
| Extracted native Skia library | `%LocalAppData%\RK Tools\LightCalcs\native\` | `App.cs` |
| Log | `Documents\LightCalcs_Debug.log` | `IO/FileLogger.cs` |
| Heatmap in a view | filled regions of types named `LightCalcs_<key>_<lo>-<hi> <unit> #n` (only types with exactly this case-sensitive prefix are the plugin's) | `Visualization/FilledRegionRenderer.cs` |
| Zones in a view | detail lines, text notes and filled regions whose line style or type is named `LightCalcs_Zone <verdict>` (same prefix rule); colours are set only when a style is created, so changes made in the model stay | `Visualization/ZoneRenderer.cs` |

Rules: enums persisted as integers are append-only; the Extensible Storage GUIDs never change; new per-area state is written in `CaptureArea`, read in `ApplyArea`, deep-copied in `AnalysisArea.DeepCopy`, normalised in `LightCalcsProject.Normalise` and hashed in `AreaFingerprint` when it changes results. Loading is tolerant: missing fields get defaults.

## The quantity registry

`Domain/ResultQuantity.cs` is an enum (append-only, persisted as int): `Illuminance = 0` and `SyntheticTest = 900`. `Domain/QuantityRegistry.cs` maps each value to a `QuantityInfo`: stable `Key` ("E", "TEST"), names (EN/ET), unit, decimals, picker and legend texts, summary style, probe flag, colour-range rules (`MinSpan`, `HalfSpanWhenFlat`, `HigherIsBetter`), threshold rules, fixed contour levels, optional categories, and `IsSyntheticTestData`. A `CalculationJobOutput` lists the quantities it holds in `Quantities`, and each `ReceiverResult.Values[i]` belongs to `Quantities[i]`. To add a quantity: add an enum member with a new number, register it, and the viewer, Revit renderer, report tables, value charts, CSV and criteria can use it. Only a real engine may produce a real quantity; `SyntheticTest` is for the harness and tests.

## Where each future capability goes

| Capability | Implement in | Plugs into | Notes |
|---|---|---|---|
| IES (LM-63) and LDT (EULUMDAT) readers | done: `Photometry/IesReader.cs`, `Photometry/EulumdatReader.cs`; lookup in `Photometry/LightDistribution.cs` | `PhotometricFileReaders.CreateDefault()` registers them; `Read` validates with `PhotometricData.Validate()` and reports unsupported/failed/invalid | An engine builds one `LightDistribution` per file and asks `IntensityAt(c, gamma)` in cd. **C0 differs per format** (`PhotometricData.C0Orientation`): along the luminaire length in IES, across it in EULUMDAT |
| Luminaire photometry assignment | done: file and turn per type on the Luminaires page (`LuminaireGroupViewModel`), `LuminaireTypeMapping.PhotometricFilePath` / `PhotometryTurnDeg`, `PhotometryLibrary`; `LightCalcsProject.ShareLightFile` / `KnownMappings` keep one file per type across the areas, `LuminaireTypeMapping.InProject` / `KeepIn` keep it out of other projects. `Report/LuminaireLibrary.cs` reads the linked folder, `UI/LibraryWindow` shows it | `RunPreflight` blocks when a type in the run has no usable photometry (`PreflightInput.PhotometryProblems`) | Flux, lamp set and emergency factor are still to come (append-only fields; add them in the fingerprint) |
| Direct illuminance engine | done: `Compute/DirectIlluminanceEngine.cs` (its doc comment states the method and the angle convention) | `LightingEngine`, for `CalculationMode.Emergency`; returns `ResultQuantity.Illuminance` | Direct light only; each luminaire in parts over its luminous opening; walls, glazing and doors opaque up to their height. Fails with a message when a source has no usable photometry or an unknown rotation |
| Emergency zones and escape routes (done) | `Domain/ZoneGeometry.cs` (evaluated part, points), `ZoneResult.cs`; Zones page in `UI/ViewModels/MainViewModel.Zones.cs` | `JobInputBuilder.ApplyAreaState` places `CalculationJobInput.ZonePoints`, a list apart from `Receivers` because the viewer and report need those to be a uniform grid; the engine returns `ZoneResults` | `CalculationZone.TaskLx` (what a high-risk area's task needs) is typed by the user, never filled in |
| Linked DWG tracing | `Revit/RevitDataCollector` (read DWG import/link polylines on the Revit thread), the result converted to `CalculationZone.CentreLine` and `Source` | `CalculationZone` stores a copy of the geometry in project coordinates, so a changed or unloaded DWG does not move saved routes | Today only `RevitLinkInstance` (Revit/IFC links) is read; DWG is new code; verify in Revit |
| EN 1838 evaluation (done for routes, open areas, places and equipment) | `Report/En1838.cs`: limits, clauses, verdict | used by the report tables, the plan figures, the viewer and the Zones and Results pages | Applied only to zones the user marked. `ReportCriteria` (rooms) stays the project's own and empty by default |
| Lux visualization | `Domain/QuantityRegistry.cs` entry for `Illuminance` (exists), `Visualization/HeatmapMath.cs`, `PlanViewerControl`, `FilledRegionRenderer` | the registry already holds lx unit, 0.5/1/5/10 lx contours and range rules; tune levels once real data exists; add zone outlines to the viewer and figures | Harness PNGs must be looked at |
| Reports | `Report/ReportBuilder.cs`, `ReportText.cs`, `Report/Pdf/SkiaReportPainter.cs` | new sections (route tables, compliance summary, luminaire photometry list) as `ReportDocument` blocks; painter changes only for new block types | Content decisions in the builder, not the painter or dialog |
| Normal lighting: reflectances | `Domain/WallLineGroup.cs` (`WallTypeInfo` gets optional reflectance), floor/ceiling values in `AnalysisSettings` or a new area part | `ComputeWall`, `CalculationJobInput.Surfaces` | Append-only fields, defaults must be explicit |
| Normal lighting (EN 12464-1) | done: `Compute/RoomLightingEngine.cs` (direct light plus `RoomRadiosity`, and UGR with `GlareRating`), `Domain/NormalLighting.cs` (settings), `Domain/RoomProfiles.cs` (room types with their required values), `Domain/TaskArea.cs` (task areas, calculation surfaces and stairs, with their points), `Domain/StairGeometry.cs` (treads, their points and their shade), `Domain/RoomLight.cs` (cylindrical, wall and ceiling values and task area results), `Report/En12464.cs` (comparison with the required values), `Report/TabularGlare.cs` (the room's UGR it judges), `UI/ViewModels/MainViewModel.Normal.cs` | `LightingEngine`, for `CalculationMode.Normal`; returns `Illuminance` and `Ugr` | Diffuse surfaces with one reflectance each for ceiling, walls and floor; flat ceilings; the engine's doc comment lists what is not modelled |
| Light scenes and dimming | done: `Domain/LightScene.cs` (groups, scenes), `Domain/GroupLight.cs` (what a group gives alone), `Compute/SceneMixer.cs` (any scene from those shares), `Report/SceneAssessment.cs` (a scene's values per room), `UI/ViewModels/MainViewModel.Scenes.cs` (Scenes page), `Report/ReportBuilder.LightScenes.cs` | `RoomLightingEngine` fills `CalculationJobOutput.GroupLights` when the area has groups; `ComputeSource.Level` dims a luminaire in a calculation and in the 3D scene | Groups and scenes change no full-light result, so `AreaFingerprint` does not hash them |
| Lighting energy (EN 15193-1) | done: `Domain/EnergyUse.cs` (settings and the numbers of the standard), `Report/EnergyAssessment.cs` (kWh a year and LENI per room), `UI/ViewModels/EnergyViewModel.cs` and `MainViewModel.Energy.cs` (Energy page), `Report/ReportBuilder.Energy.cs` | worked out from a stored job; no engine is involved | The settings change no lighting result, so `AreaFingerprint` does not hash them |
| Outdoor areas (EN 12464-2) | done: `Compute/ExteriorLightingEngine.cs` (direct light, RG, light upwards), `Domain/ExteriorLighting.cs` (settings), `Domain/ExteriorProfiles.cs` (kinds of area with their required values), `Report/En12464Part2.cs` (comparison), `Report/ReportBuilder.Exterior.cs`, `UI/ViewModels/MainViewModel.Exterior.cs` | `LightingEngine`, for `CalculationMode.Exterior`; returns `Illuminance` and `OutdoorGlare` | `JobInputBuilder.BuildingsIn` cuts buildings out; `LuminaireTypeMapping.TiltDeg` and `LightAboveM` aim and lift the light, in every mode where they are set |
| Room-by-room report | `Report/ReportBuilder.Rooms.cs` (pages), `Report/ReportText.Rooms.cs` (texts), `Report/LuminaireArticle.cs` (article data, polar curve, arrangement, working plane), `Compute/GlareTable.cs` (UGR table) | new pages as `ReportBlock`s, switched by `ReportOptions`; `ReportLayout.ByArea` is the shorter report |
| Normal lighting: uniformity, glare | new `ResultQuantity` members (for example uniformity, UGR), registered in `QuantityRegistry`; summaries via `FieldSummary` (`UniformityMinToAvg`, `MaxToMinRatio` exist) | report criteria and viewer pick them up through the registry | Glare needs observer positions: new job input, not a grid value |

## Seams that exist but are unused

`ZoneKind.HighRiskTaskArea`. Unit tests in `LightingSeamTests.cs` pin its shape and round trips.
