# Architecture

How LightCalcs is put together today, and where each planned capability plugs in. Status: there is no lighting engine; see [migration.md](migration.md) and [roadmap.md](roadmap.md).

## Folders and boundaries

| Folder / namespace | Content | Revit-free | WPF-free |
|---|---|---|---|
| `Revit/` | `RevitApiDispatcher`, `RevitDataCollector`, `ProjectModelStorage`, `LuminaireRotationStorage`, `RevitCompat`, `UnitConversion` | no | yes |
| `Commands/` | `LightCalcsCommand` (opens the window) | no | no |
| `App.cs` | ribbon button, native Skia preload | no | yes |
| `Domain/` | job input/output, `ResultQuantity`/`QuantityRegistry`, areas, rooms, walls, grid, luminaires, `JobInputBuilder`, `RunPreflight`, `CalculationZone`, IFC wall reading | yes | yes |
| `Compute/` | `ICalculationEngine`, `JobRunner`, `UnavailableEngine` | yes | yes |
| `Photometry/` | `PhotometricData`, `PhotometricFileReaders` with `IesReader` and `EulumdatReader`, `LightDistribution` (candela at any angle), `PhotometricFileStamp` | yes | yes |
| `Visualization/HeatmapMath.cs` | colour range, gradient, grid placement, strip merging, contour lines, legend bands | yes | yes |
| `Visualization/FilledRegionRenderer.cs` | draws the strips as filled regions in a plan view | no | yes |
| `Report/` | `ReportBuilder`, `RoomStatistics`, `CriteriaEvaluator`, `PlanFigureBuilder`, `ReportSettings`, `ReportText` (EN/ET), `ReportDocument` | yes | yes |
| `Report/Pdf/` | `SkiaReportPainter`, `PdfReportWriter` (SkiaSharp) | yes (needs Skia) | yes |
| `IO/` | `ProjectStore`, `SettingsStore`, `JobSerializer`, `FileLogger` | yes | yes |
| `UI/` | `MainWindow`, `MainViewModel`, `PlanViewerControl`, `ReportWindow`, themes, converters | no | no |

Side projects, not part of the plugin DLL (the main `LightCalcs.csproj` removes their folders):

| Project | What it compiles from the plugin | Purpose |
|---|---|---|
| `LightCalcs.Tests` (xunit) | `Domain/`, `Photometry/`, `Compute/`, `Visualization/HeatmapMath.cs`, `Report/*.cs` (not `Report/Pdf`), and from `IO/` only `FileLogger`, `SettingsStore`, `ProjectStore`, `JobSerializer` | unit tests |
| `LightCalcs.Harness` | `Domain/`, `Photometry/`, `Compute/`, `HeatmapMath`, `Report/*.cs`, `Report/Pdf/*.cs`, `IO/FileLogger`, `IO/JobSerializer` | scenarios, PNGs, PDF reports, plus its own `SyntheticFieldEngine` |
| `LightCalcs.CompileCheck` | every plugin `.cs` (all of the above plus `Revit/`, `UI/`, `Commands/`, `App.cs`) against NuGet reference assemblies, with `XamlStubs.cs` and generated `XamlIcons.g.cs` | proves the Revit and WPF code compiles for net48 and net8.0-windows without Revit |
| `scripts/` | `selftest.sh` runs all layers (the harness in English and with the Estonian report); `xamlcheck.py` checks XAML | |

How "Revit-free" is enforced: the Tests and Harness projects compile those folders as plain source files and reference no Revit or WPF assemblies, so a stray `using Autodesk.Revit` or `System.Windows` in `Domain/`, `Compute/`, `Photometry/`, `Report/` or `HeatmapMath.cs` breaks their build. `Report/Pdf/` is Revit-free but is compiled only by the harness and the plugin, because it needs SkiaSharp. There is no analyzer rule beyond that. The practical rule: new code that does not need Revit or WPF goes in a Revit-free folder, so the harness covers it.

## Data flow

```
Revit model                                   user input (pages)
  |  picked luminaires, detail lines, links,    |  wall types, mounting, grid values,
  |  IFC link walls, levels                     |  group parameter, boundary
  v                                             v
Revit/RevitDataCollector  --(on Revit thread, via RevitApiDispatcher)-->  plain data:
        LuminaireInstance, WallLineGroup, WallSegment2D, RoomPolygon, ...
                                  |
                      UI/ViewModels/MainViewModel (ApplyArea / CaptureArea; one AnalysisArea at a time)
                                  |
                      Domain/JobInputBuilder  (sources, walls, rooms, receivers)
                                  v
                          CalculationJobInput
                                  |
                  Compute/JobRunner  (thread-pool task, cancel, progress, saves job JSON)
                                  v
                  ICalculationEngine.Compute   <-- JobRunner.DefaultEngine(): UnavailableEngine today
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
- Report building and PDF painting do not touch Revit; they run on background threads from the report dialog.

## Persistence map

| What | Where | Code |
|---|---|---|
| Areas of a project (boundary, walls, luminaires, grid settings, mode, zones, last result path and fingerprint) and report options | `%AppData%\RK Tools\LightCalcs\projects\<project>.json` | `IO/ProjectStore.cs`, `LightCalcsProject` in `Domain/AnalysisArea.cs` |
| Copy of the areas inside the Revit model | DataStorage element, schema `LightCalcsProjectAreas` (GUID in `Revit/ProjectModelStorage.cs`) | `Store in model` / `Load from model` buttons |
| Luminaire rotation correction | per-element Extensible Storage, schema `LightCalcsLuminaireRotation` | `Revit/LuminaireRotationStorage.cs` |
| User settings and luminaire type library | `%AppData%\RK Tools\LightCalcs\settings.json` | `IO/SettingsStore.cs` |
| Job input and output (results) | `%AppData%\RK Tools\LightCalcs\jobs\` | `IO/JobSerializer.cs`; results are not stored in the model |
| Window state, theme, last page | `%LocalAppData%\RK Tools\LightCalcs\ui.json` | `UI/Themes/ThemeManager.cs` |
| Extracted native Skia library | `%LocalAppData%\RK Tools\LightCalcs\native\` | `App.cs` |
| Log | `Documents\LightCalcs_Debug.log` | `IO/FileLogger.cs` |
| Heatmap in a view | filled regions of types named `LightCalcs_<key>_<lo>-<hi> <unit> #n` (only types with exactly this case-sensitive prefix are the plugin's) | `Visualization/FilledRegionRenderer.cs` |

Rules: enums persisted as integers are append-only; the Extensible Storage GUIDs never change; new per-area state is written in `CaptureArea`, read in `ApplyArea`, deep-copied in `AnalysisArea.DeepCopy`, normalised in `LightCalcsProject.Normalise` and hashed in `AreaFingerprint` when it changes results. Loading is tolerant: missing fields get defaults.

## The quantity registry

`Domain/ResultQuantity.cs` is an enum (append-only, persisted as int): `Illuminance = 0` and `SyntheticTest = 900`. `Domain/QuantityRegistry.cs` maps each value to a `QuantityInfo`: stable `Key` ("E", "TEST"), names (EN/ET), unit, decimals, picker and legend texts, summary style, probe flag, colour-range rules (`MinSpan`, `HalfSpanWhenFlat`, `HigherIsBetter`), threshold rules, fixed contour levels, optional categories, and `IsSyntheticTestData`. A `CalculationJobOutput` lists the quantities it holds in `Quantities`, and each `ReceiverResult.Values[i]` belongs to `Quantities[i]`. To add a quantity: add an enum member with a new number, register it, and the viewer, Revit renderer, report tables, value charts, CSV and criteria can use it. Only a real engine may produce a real quantity; `SyntheticTest` is for the harness and tests.

## Where each future capability goes

| Capability | Implement in | Plugs into | Notes |
|---|---|---|---|
| IES (LM-63) and LDT (EULUMDAT) readers | done: `Photometry/IesReader.cs`, `Photometry/EulumdatReader.cs`; lookup in `Photometry/LightDistribution.cs` | `PhotometricFileReaders.CreateDefault()` registers them; `Read` validates with `PhotometricData.Validate()` and reports unsupported/failed/invalid | An engine builds one `LightDistribution` per file and asks `IntensityAt(c, gamma)` in cd. **C0 differs per format** (`PhotometricData.C0Orientation`): along the luminaire length in IES, across it in EULUMDAT |
| Luminaire photometry assignment UI | `UI/` (Luminaires page, per-type file picker, reader feedback), `Domain/LuminaireTypeMapping` (add flux, lamp count, emergency factor, append-only), `MainViewModel` | `LuminaireTypeMapping.PhotometricFilePath` is already stored, fingerprinted and passed in `ComputeSource.Mapping`; add the fields to `JobInputBuilder.BuildSource` | Add new state in `CaptureArea`/`ApplyArea` and the fingerprint; `RunPreflight` should block when a luminaire has no usable photometry |
| Direct illuminance engine | new `Compute/DirectIlluminanceEngine.cs` implementing `ICalculationEngine`; pure geometry and photometry helpers beside it | change `JobRunner.DefaultEngine()` (the single selection point); the engine reads `CalculationJobInput`, returns `ResultQuantity.Illuminance` with `Status = Completed`; `UnavailableEngine` stays for the case where it cannot run | Follow the contract in the `ICalculationEngine` doc comment; point-source inverse-square with cosine factors first; obstruction by `Walls` later; tests against closed-form cases |
| Emergency zones and escape routes | `Domain/CalculationZone` (exists, persisted, no UI), a new `Domain/` zone-to-receiver builder next to `ReceiverGrid`, a "Zones" part of the UI | `AnalysisArea.Zones` and `AnalysisArea.Mode`; the builder is called from `JobInputBuilder` so the job carries receivers tagged by zone | Receivers need a zone id/kind (extend `ReceiverPoint`); route width, 0.5 m edge strip and open-area rules from EN 1838 are decided here |
| Linked DWG tracing | `Revit/RevitDataCollector` (read DWG import/link polylines on the Revit thread), the result converted to `CalculationZone.CentreLine` and `Source` | `CalculationZone` stores a copy of the geometry in project coordinates, so a changed or unloaded DWG does not move saved routes | Today only `RevitLinkInstance` (Revit/IFC links) is read; DWG is new code; verify in Revit |
| EN 1838 evaluation | `Report/CriteriaEvaluator.cs` and `Report/ReportSettings.cs` (`ReportCriteria`), possibly a new `Report/EmergencyCriteria.cs` | per-zone-kind criteria on `Illuminance` (minimum on route centre line, uniformity max:min, open-area minimum, and so on), shown in the report's criteria section and room/zone tables | Put the limits in code with the standard clause named, never silently as defaults for other uses; `QuantityInfo` categories can also drive pass/fail colours |
| Lux visualization | `Domain/QuantityRegistry.cs` entry for `Illuminance` (exists), `Visualization/HeatmapMath.cs`, `PlanViewerControl`, `FilledRegionRenderer` | the registry already holds lx unit, 0.5/1/5/10 lx contours and range rules; tune levels once real data exists; add zone outlines to the viewer and figures | Harness PNGs must be looked at |
| Reports | `Report/ReportBuilder.cs`, `ReportText.cs`, `Report/Pdf/SkiaReportPainter.cs` | new sections (route tables, compliance summary, luminaire photometry list) as `ReportDocument` blocks; painter changes only for new block types | Content decisions in the builder, not the painter or dialog |
| Normal lighting: reflectances | `Domain/WallLineGroup.cs` (`WallTypeInfo` gets optional reflectance), floor/ceiling values in `AnalysisSettings` or a new area part | `ComputeWall`, `CalculationJobInput.Surfaces` | Append-only fields, defaults must be explicit |
| Normal lighting: interreflection (radiosity) | new `Compute/` engine (separate from the direct engine, same interface) with patch discretisation of `Surfaces`/`Rooms` | selected via `JobRunner.DefaultEngine()` or by `CalculationMode` on the area | `AnalysisArea.Mode` (`Emergency` / `Normal`) is stored but unused; choose the engine from it |
| Normal lighting: uniformity, glare | new `ResultQuantity` members (for example uniformity, UGR), registered in `QuantityRegistry`; summaries via `FieldSummary` (`UniformityMinToAvg`, `MaxToMinRatio` exist) | report criteria and viewer pick them up through the registry | Glare needs observer positions: new job input, not a grid value |

## Seams that exist but are unused

`LuminaireTypeMapping.PhotometricFilePath`, `ComputeSource.Mapping`, `CalculationZone` / `ZoneKind` / `CalculationMode` on `AnalysisArea`, `PhotometricFileReaders` and `LightDistribution` (tested, not called by the plugin yet), `ICalculationEngine` with `UnavailableEngine`, and `ResultQuantity.Illuminance` (registered, never produced). Unit tests in `LightingSeamTests.cs` pin their shapes and round trips.
