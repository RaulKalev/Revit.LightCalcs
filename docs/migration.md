# Migration from SoundCalcs to LightCalcs

LightCalcs is a copy of SoundCalcs (an acoustic SPL/STI Revit plugin) with the identity changed, the acoustic physics removed and the rest made neutral. **No lighting calculation was implemented.** The work was done in a separate working copy (git branch `claude/soundcalcs-lightcalcs-migration-0373ac`); nothing was pushed and the SoundCalcs repository was not modified.

Four stages:

1. Identity rename and independent persistence, checked by the physics harness giving identical numbers.
2. Results made domain-neutral while the acoustic engine still ran (quantity registry, engine interface), checked by identical harness numbers and (almost) identical PNGs.
3. Acoustics removed; the default engine is `UnavailableEngine`; the harness runs on a labelled synthetic engine.
4. Speaker to luminaire terminology, and a few extension points for the lighting work.

## What changed, by area

### Revit integration (`App.cs`, `Commands/`, `Revit/`)

| Change | Detail |
|---|---|
| Renamed | `SoundCalcsCommand` to `LightCalcsCommand`; button text "Light Calcs"; embedded icon `Assets/LightCalcs.tiff`; pack URI `/LightCalcs;component/Assets/LightCalcs.tiff`; namespace `LightCalcs`; assembly `LightCalcs` |
| Kept | `RevitApiDispatcher` (ExternalEvent queue), `RevitDataCollector` (luminaires, detail lines, links, IFC link walls, wall groups), `RevitCompat`, `UnitConversion`, `ProjectModelStorage` (areas in the model), the shared "RK Tools" tab and "Tools" panel |
| Changed | `SpeakerRotationStorage` became `LuminaireRotationStorage` with a new schema; its legacy-schema fallback (the old "AimAngleDeg" schema) was removed; `OnShutdown` no longer removes the shared panel; default element category is Lighting Fixtures (was Data Devices) |
| New | `deploy/LightCalcs.addin` (SoundCalcs had no manifest in the repository) |

### Domain, geometry and grid (`Domain/`)

| Change | Detail |
|---|---|
| Kept as is | `Vec2`, `Vec3`, `Triangle`, `Polygon`, `RoomPolygon`, `RoomDetector`, `ReceiverGrid`, `ReceiverPoint`, `WallFootprint`, `WallSegment2D`, `WallLineGroup`, `WallTypeEstimator`, IFC wall reading and building, `LinkSelection`, `ModelSync`, `RunPreflight` (plus the engine check) |
| Renamed | `SpeakerInstance` to `LuminaireInstance`, `SpeakerTypeGroup` to `LuminaireTypeGroup`; A/B line to luminaire group; `AcousticJobInput/Output` to `CalculationJobInput/Output` |
| Replaced | `SpeakerProfileMapping` by `LuminaireTypeMapping` (mounting plus `PhotometricFilePath`); fixed acoustic result fields by `ResultQuantity`, `QuantityRegistry`, `ReceiverResult.Values`, `FieldSummary` |
| Removed | `OctaveBands`, `PolarTable`, `SpeakerResponsePresets`, `SurfaceMaterials` |
| New | `ICalculationEngine`, `UnavailableEngine`, `AreaResultStatus` (split out), `CalculationZone` with `ZoneKind` and `CalculationMode` (on `AnalysisArea`), `ResultSummaryRow` |
| Defaults | Calculation height 0.0 m (was 1.2 m), boundary offset 0.5 m (was 0.3 m) |

### Results and visualization (`Visualization/`, `Domain/QuantityRegistry.cs`)

`HeatmapMath` (viewer range, gradient, grid placement, strip merging, contour lines, legend bands) is kept and now takes a `QuantityInfo` instead of switching on acoustic modes. `FilledRegionRenderer` is kept. `AvfHeatmapRenderer` and `VisualizationMode` were removed (see Decisions). The plan viewer and the Revit renderer read the colour range, legend, contour levels and threshold rules from the registry.

### Report (`Report/`, `Report/Pdf/`)

Builder, statistics, plan figures, criteria evaluator, English/Estonian text, CSV and the Skia painter are kept. Removed: `SpeakerContributions` and every acoustic section, table column and criterion default (STI categories, SPL targets, RT60). Criteria are now neutral: minimum, average and max:min on a chosen quantity, with no targets filled in. Report options store quantities as `ResultQuantity` lists.

### UI (`UI/`)

Window, styles, theme manager, plan viewer, report dialog, converters, motion and numeric input are kept; no redesign. Pages are now Model, Luminaires, Grid, Run, Results (`LightCalcsPage`). Removed: the octave-band tables and RT60/noise/STC/material controls, the speaker profile editor and `BandFields`; `SpeakerGroupViewModel` became `LuminaireGroupViewModel`. Added: the Run page notice while the engine is unavailable. `SoundCalcsStyles.xaml` became `LightCalcsStyles.xaml`; `AcousticViewerControl` became `PlanViewerControl`.

### Persistence (`IO/`)

`ProjectStore`, `SettingsStore`, `JobSerializer`, `FileLogger` are kept with new folder names. `CalculationJobOutput.SchemaVersion` is 2 (1 was the fixed acoustic layout). Project files carry the new `Mode` and `Zones` per area. See the identifier table below.

### Tests, harness and tooling

| Item | Before | Now |
|---|---|---|
| Solution and projects | `SoundCalcs.*` | `LightCalcs.sln`, `LightCalcs.Tests`, `LightCalcs.Harness`, `LightCalcs.CompileCheck` |
| Unit tests | 293 (2 failing because of the culture bug) | 218 passing; the acoustic physics, directivity, STI and lattice tests were removed; result-model, seam and neutral report tests added |
| Harness scenarios | acoustic scenarios, IEC reference and measurement cases (417 checks) | `default_engine`, `two_rooms`, `aimed_elements`, `wall_types`, `l_shape`, `ifc_walls` (180 checks), filled by `SyntheticFieldEngine` |
| Scripts | `selftest.sh`, `xamlcheck.py` | same, with the new names |

## Component inventory

**Reuse unchanged** (apart from the namespace): vectors and polygons, room detection, receiver grid, wall grouping and type estimation, IFC wall reading/building, link selection, model sync, Revit dispatcher, data collector, compat and unit helpers, project/settings/job storage mechanics, the theme system and styles, plan viewer mechanics, heatmap strip merging and contour tracing, report layout, PDF writer, harness raster and rendering checks.

**Reuse with adaptation**: `HeatmapMath` and the renderers (registry-driven), `ReportBuilder`/`CriteriaEvaluator`/`ReportSettings` (neutral criteria and quantities), `JobRunner` (engine interface), `JobInputBuilder` (luminaire sources, neutral walls), `AnalysisSettings` (new defaults), `RunPreflight` (engine blocker), `LuminaireRotationStorage` (new schema), `MainViewModel` and the XAML (luminaire terms, no acoustic controls), `AnalysisArea` (mode, zones).

**Removed or isolated**: SPL, STI, RT60, STC, octave bands, speaker directivity and polar tables, surface materials, speaker profiles, shoebox lattice, the AVF heatmap renderer, all acoustic tests and scenarios, the acoustic example CSV files. Nothing acoustic is kept as dead code; the original is in the SoundCalcs repository. Isolated: `SyntheticFieldEngine` (harness only) and `ResultQuantity.SyntheticTest`.

**New functionality required later**: IES/LDT readers and photometry assignment, the direct illuminance engine, emergency zones and escape-route generation (including DWG tracing), EN 1838 evaluation, lux visualization details, Revit luminaire integration (flux, lamp count, emergency factor), then reflectances, interreflection, uniformity and glare. Where each goes: [architecture.md](architecture.md); order: [roadmap.md](roadmap.md).

## Identity and persistence strategy

Rule: LightCalcs and SoundCalcs must be installable together and usable on the same Revit model, without reading, overwriting or deleting each other's data. Every identifier below was changed on purpose. All values were read from the current code.

| Identifier | SoundCalcs | LightCalcs | Why |
|---|---|---|---|
| Project-areas schema GUID (`Revit/ProjectModelStorage.cs`) | `B3E5C1A2-6F47-4D8E-9C21-5A7D0E3F8B64` | `7CB5A159-A0AA-4E3A-B8FD-E3A348C062ED` | Revit schemas are global by GUID; a shared GUID would make one plugin read the other's areas |
| Project-areas schema name | `SoundCalcsProjectAreas` | `LightCalcsProjectAreas` | Schema names must be unique too |
| Luminaire rotation schema GUID (`Revit/LuminaireRotationStorage.cs`) | `7C2E4A91-3B5D-4E8F-A1C6-D09B2F7E5A34` | `27DC2EC2-FF95-40EA-A0A8-D99E9DF553FD` | Same reason; also stops LightCalcs deleting SoundCalcs' speaker aim data |
| Luminaire rotation schema name | `SoundCalcsSpeakerAimOffset` | `LightCalcsLuminaireRotation` | Same |
| Legacy aim schema `3F8A1B2C-D4E5-4F60-9A7B-C8D9E0F12345` (field `AimAngleDeg`) | read and removed on migration | not referenced | LightCalcs must never touch SoundCalcs data |
| Assembly GUID (`Properties/AssemblyInfo.cs`) | `A1B2C3D4-E5F6-4A5B-8C9D-0E1F2A3B4C5D` | `80C456DC-CFD5-47AD-BE81-EAD58190A8DB` | Distinct COM/type-library identity |
| AddInId (`deploy/LightCalcs.addin`) | none in the repository | `069B4E03-0424-413C-A39D-70E327EC92EC` | Revit loads only one add-in per AddInId |
| Assembly, namespace, command, embedded icon, pack URI | `SoundCalcs...` | `LightCalcs...` | Two plugins with the same assembly name collide in the add-in loader |
| Embedded native Skia resource | `SoundCalcs.Native.libSkiaSharp.dll` | `LightCalcs.Native.libSkiaSharp.dll` | Resource names are per assembly, but kept consistent |
| `%AppData%\RK Tools\...` folder | `SoundCalcs` (`settings.json`, `projects\`, `jobs\`) | `LightCalcs` (same files) | Separate user data |
| `%LocalAppData%\RK Tools\...` folder | `SoundCalcs` (`ui.json`, `native\`) | `LightCalcs` (`ui.json`, `native\`) | Separate UI state and extracted native library |
| Log file (`IO/FileLogger.cs`, in Documents) | `SoundCalcs_Debug.log` | `LightCalcs_Debug.log` | Separate logs |
| Analysis display (AVF) schema name | `SoundCalcs SPL` (`AvfHeatmapRenderer`) | none; the renderer was removed | Nothing of LightCalcs registers an analysis display style |
| Filled-region type prefix (`HeatmapMath.RegionTypePrefix`) | `SC_` | `LightCalcs_` | LightCalcs' "remove old heatmap" must only delete its own region types; names are `LightCalcs_<key>_<lo>-<hi> <unit> #n`. The first draft used `LC_` with a case-insensitive match, which would have claimed any user or third-party type starting with "LC_"; the prefix is now distinctive and compared exactly (ordinal) |
| Ribbon | tab "RK Tools", panel "Tools", button "Sound Calcs" | same tab and panel, button "Light Calcs" | The tab and panel are shared on purpose; only the button differs |

Consequences:

- **LightCalcs never reads SoundCalcs data and has no migration path from it.** No area, setting, job file, model storage or rotation from SoundCalcs is imported. The acoustic settings would be meaningless for lighting.
- The two Extensible Storage GUIDs are now permanent: **never change them** after LightCalcs data exists in a model.
- `ResultQuantity` values 1000 to 1011 were temporary acoustic quantities during the migration and are reserved; never reuse them.

## Decisions

- **Results as a quantity registry.** `ResultQuantity` (append-only, persisted as int) plus `QuantityRegistry` hold unit, format, colour range, legend, contour levels and categories. Viewer, Revit renderer, report and harness read them, so a new quantity (lux, uniformity, a glare index) is a registry entry, not new drawing code. `ReceiverResult.Values` is an array indexed by `CalculationJobOutput.Quantities`.
- **Engine stub and preflight blocker.** `JobRunner.DefaultEngine()` returns `UnavailableEngine`. `RunPreflight` turns that into a blocker ("Calculation not available") with the reason, the Run page shows it, and `JobRunner.Compute` returns `EngineUnavailable` with no results even if called directly. Nothing in the plugin can produce a value. Run all areas and the report dialog's Calculate are disabled with the same reason, and the empty states say why there are no results. `JobRunner.Normalise` checks what an engine returns (one result per receiver in order, one value per registered quantity; infinities become NaN, summaries recomputed) and fails the job otherwise; `CalculationJobOutput.Warnings` carries non-fatal engine diagnostics; the job input carries the area's `Mode` and `Zones`.
- **Synthetic harness data, labelled.** The harness needs fields to test drawing and reports. `LightCalcs.Harness/SyntheticFieldEngine.cs` writes closed-form fields of `ResultQuantity.SyntheticTest`; the label "SYNTHETIC TEST DATA – NOT A LIGHTING RESULT" is in every legend, report page header, the cover and the PDF title, and is asserted by the harness (in both report languages; CSV files start with a notice line). The engine is not compiled into the plugin, and the plugin's load paths (`JobSerializer.RejectReason`) refuse outputs with synthetic or unknown quantities, so harness files can never be drawn in the viewer or the model.
- **Neutral wall types.** Solid, glazing, door, partition, open: a kind of element, with no optical values. Reflectances and transmittance come with normal lighting.
- **Neutral criteria.** Minimum, average and max:min on a chosen quantity, no standard's defaults. EN 1838 limits are added when the evaluation is implemented, not guessed now.
- **Calculation height 0 m, boundary offset 0.5 m.** EN 1838 escape routes are judged on the floor, and a 0.5 m border is kept clear of walls. These replace SoundCalcs' 1.2 m ear height and 0.3 m offset. Both are editable per area. They are working defaults, not a statement of the standard (EN 1838 also has rules about route width that this does not implement).
- **Default category Lighting Fixtures** (`OST_LightingFixtures`), was Data Devices.
- **AVF renderer removed.** `AvfHeatmapRenderer` (a Revit analysis display using a schema named "SoundCalcs SPL") and `VisualizationMode` (SPL, dBA, STI, C80 and octave-band modes) were acoustic-mode specific; the filled-region renderer is the one the registry drives. A 3D analysis display may return later if needed (roadmap, later).
- **Culture fix.** Legend labels and filled-region type names used the OS decimal comma (a bug already present in SoundCalcs, which made 2 of its 293 unit tests fail). They are now formatted with the invariant culture so names stay stable across machines.
- **Shared ribbon panel on shutdown.** `OnShutdown` no longer calls `ribbonPanel.Remove()`: the "RK Tools" / "Tools" panel is shared with other plugins and removing it would delete their buttons.
- **Seams only.** `LuminaireTypeMapping.PhotometricFilePath`, `CalculationZone`, `CalculationMode`, `Photometry/` and the documented `ICalculationEngine` are stored, validated and tested but have no UI and no behaviour.

## Build and verification report

State when this was written, on the Windows development machine (run by the stage engineers; this document's author did not run builds):

| Check | Result |
|---|---|
| `bash scripts/selftest.sh`, unit tests | 218 passed at the end of the migration; 232 after the review fixes |
| XAML checks (`scripts/xamlcheck.py`) | OK |
| Compile check, net48 and net8.0-windows (`LightCalcs.CompileCheck`) | OK both targets |
| Harness (`--out harness-output --report`) | 180 passed, 0 warnings, 0 failed |
| Harness, Estonian report (`--out harness-output-et --report-lang et`, now part of `selftest.sh`) | 175 passed / 5 failed at the end of the migration; 180 passed, 0 failed after the review fixes |
| `dotnet build LightCalcs.csproj -c Release` | OK for net48 and net8.0-windows, 4 warnings (CS0618, obsolete API, in `Revit/RevitCompat.cs`; present before the migration) |
| Stage 1 and 2 regression | Physics harness gave identical numbers after the rename; after the results refactor, 172 of 187 PNGs were byte-identical and the rest differed only in timestamp or legend text |

The Estonian harness run's 5 failures (the synthetic-data notice cut off in the page header, the plan legends in English) are fixed: the notice has its own header line that is never shortened (`ReportDocument.HeaderNotice`), plan legends use the report language, and CSV files of synthetic data start with a `# …` notice line. `scripts/selftest.sh` runs the Estonian report on every run.

**Not verified, because it needs a Revit session:**

- Loading the add-in from the manifest in Revit 2024 and 2026; the ribbon button and icon.
- The WPF window at runtime: styling, navigation, the plan viewer's motion, high-contrast and text-size behaviour.
- Picking elements, reading detail lines, links and IFC links, wall groups.
- Extensible Storage round trips (areas in the model, luminaire rotation) and the new schemas being created.
- Drawing and deleting filled regions (`LightCalcs_` types) in a plan view, and that types of other names (e.g. a user's `LC_…` type) are left alone.
- Report dialog and PDF saving with real Revit data.
- Running Revit with SoundCalcs and LightCalcs loaded together.

## Acceptance criteria

| Criterion | Status | Basis |
|---|---|---|
| SoundCalcs unchanged | Verified by process | Work was in a separate LightCalcs working copy, nothing was pushed, the SoundCalcs GitHub repository was not modified |
| LightCalcs is an independent solution | Verified by build | `LightCalcs.sln`, own projects; builds without reference to SoundCalcs |
| Names, assemblies, commands, manifests renamed | Verified by reading code and build | Namespaces, assembly name, command, pack URI, resource names, `deploy/LightCalcs.addin` |
| Revit 2024 and 2026 configurations preserved | Verified by build | `TargetFrameworks net48;net8.0-windows`, separate Nice3point API packages; both build in Release. Loading in Revit is NOT verifiable without Revit |
| Both compile | Verified by build | Release build and compile check, both targets |
| WPF styling, navigation, reusable UI preserved | Verified by reading code and XAML checks; runtime NOT verifiable without Revit | Same tokens, palettes, styles and pages; `xamlcheck.py` OK |
| Area management functional | Verified by unit tests for storage, fingerprint, status and copies; UI NOT verifiable without Revit | `ProjectStoreTests`, area code in `MainViewModel` unchanged in behaviour |
| Grid generation preserved | Verified by tests and harness | `RoomDetectorTests`, `HeatmapMathTests`, harness scenarios on room and receiver geometry |
| Revit geometry and linked-model infrastructure retained | Verified by reading code and compile; behaviour NOT verifiable without Revit | `RevitDataCollector`, IFC link walls, `LinkSelection`; IFC parsing is unit tested |
| Heatmap and visualization retained | Verified by harness PNGs for the viewer and the Revit strip plan; the Revit drawing itself NOT verifiable without Revit | `HeatmapMath`, `FilledRegionRenderer` |
| Persistence without identifier collisions | Verified by reading code (GUIDs, names, paths, prefix differ from SoundCalcs); Revit behaviour with both installed NOT verifiable without Revit | Table above |
| Reporting preserved | Verified by unit tests and harness PDF/PNG pages | `ReportBuilderTests`, harness `--report` |
| Acoustics removed, isolated, documented | Verified by reading code | No acoustic types or text remain in the plugin; this document |
| No fake lighting results | Verified by tests and reading code | `UnavailableEngine`, `ResultModelTests`, synthetic data only in the harness and labelled; no plugin code produces `Illuminance` |
| No unnecessary UI redesign | Verified by reading code | Same layout and styles; only terms and acoustic controls changed |
| Ready for the next phase | Partly | Seams, interfaces and tests are in place (see architecture.md); the first Revit session is still needed to confirm the base |
