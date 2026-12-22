# LightCalcs — notes for Claude

Revit plugin (net48 + net8.0-windows, WPF). The engine seam (`ICalculationEngine`, `JobRunner`; the default is `LightingEngine`, which picks by the area's mode: `DirectIlluminanceEngine`, direct light only, for emergency lighting; `RoomLightingEngine`, with reflections and UGR, for normal lighting) is Revit-free in `Compute/`, the job model in `Domain/`, the IES/LDT readers, the intensity lookup (`LightDistribution`) and the file cache (`PhotometryLibrary`) in `Photometry/`. The harness runs the plugin's engine in the `direct_*` scenarios and fills the other jobs with its own `SyntheticFieldEngine` (labelled test data, never in the plugin). The visualization math shared by the viewer, the Revit renderer and the report is in `Visualization/HeatmapMath.cs`. Report content is Revit- and Skia-free in `Report/`; `Report/Pdf/` paints it with SkiaSharp (PDF, dialog preview, harness PNGs). A project's areas live in `%AppData%\RK Tools\LightCalcs\projects\` (`IO/ProjectStore.cs`); `MainViewModel` shows one area at a time (`ApplyArea` / `CaptureArea`). The Revit manifest template is `deploy/LightCalcs.addin` (LightCalcs' own AddInId).

## Verifying changes (no Revit / Windows needed)

Run `scripts/selftest.sh` (it runs the harness twice: English into `harness-output/`, Estonian report into `harness-output-et/`). See TESTING.md for details.

- `dotnet test LightCalcs.Tests` runs the unit tests.
- `python3 scripts/xamlcheck.py` checks the XAML (keys, styles, handlers, bindings, icons). Run it after editing any `.xaml`, before the compile check.
- `dotnet build LightCalcs.CompileCheck -p:EnableWindowsTargeting=true` compiles all plugin C# for both targets. Run it after touching anything under `UI/`, `Revit/`, `Visualization/` or `Commands/`. If you add an `x:Name` that code-behind uses, add it to `LightCalcs.CompileCheck/XamlStubs.cs`.
- `dotnet run -c Release --project LightCalcs.Harness -- --out harness-output --report` runs the scenario checks and writes `report.md`, PNGs and each scenario's PDF report with one PNG per page. **Look at the PNGs** (Read tool) after changing calculations, rendering or the report, because some bugs only show up visually (streaks, blocky patches, wrong orientation, overlapping labels, clipped tables).

Before changing a calculation, run the harness first to get a baseline. If you fix a known FAIL/WARN, check that it turns green and that nothing else regresses.

## Conventions

- Plugin code must stay C# compatible with net48 (no records/init-only setters).
- The main `LightCalcs.csproj` globs `**/*.cs`. New side projects must be excluded there, as `LightCalcs.Tests`, `LightCalcs.Harness` and `LightCalcs.CompileCheck` are.
- UI follows the Sentinel design language (docs/design.md): colours only as `DynamicResource` palette keys from `UI/Themes/DarkTheme.xaml` / `LightTheme.xaml` (add new keys to both and to `ThemeManager.BuildHighContrast`), sizes and type from `Tokens.xaml`, control styles from `LightCalcsStyles.xaml`. `PlanViewerControl` must use `DynamicResource` (it loads before it joins the window).
- Keep new job-building logic in `Domain/JobInputBuilder.cs` and rendering decisions in `HeatmapMath` so the harness exercises them. Report content decisions go in `Report/` (builder, figures, criteria), not in the painter or the dialog.
- New per-area state must be written in `CaptureArea` and read in `ApplyArea` (and hashed in `AreaFingerprint` if it changes results). `AnalysisArea.Mode` and `AnalysisArea.Normal` (reflectances, ceiling and eye height, required values) live on the area itself (not in `Settings`, which `CaptureArea` rebuilds) and is deep-copied in `DeepCopy` and normalised in `LightCalcsProject.Normalise`.
- An area holds emergency and normal lighting (`AnalysisArea.SwitchTo`, `LightingState`): the area's own properties are the shown lighting, `Other` the one waiting. State that belongs to one lighting must be added to `LightingState`, `Shown`, `SwitchTo` and `DiffersFrom`; what both share stays on the area only. `AnalysisArea.In(mode)` gives either one for reading.
- Enums persisted as integers (`MountingType`, `GroupFilterType`, `ZoneKind`, `CalculationMode`, `ResultQuantity`, the `Photometry` enums) are append-only. `LightCalcsPage` member names are data (page titles, `RunPreflight.FixPage`, `ui.json` `LastPage`).

## Rules for the lighting work

- `ResultQuantity` is append-only and persisted as an int; give a new quantity a new number and register it in `QuantityRegistry` (1000–1011 are reserved, never reuse). Enums persisted as ints are append-only too, and `AreaFingerprint` hashes `CalculationMode` by name, so do not rename its members.
- The Extensible Storage schema GUIDs and names (`Revit/ProjectModelStorage.cs`, `Revit/LuminaireRotationStorage.cs`), the AddInId in `deploy/LightCalcs.addin`, the `LightCalcs_` region-type prefix (`HeatmapMath.RegionTypePrefix`, compared exactly and case-sensitively) and the `RK Tools\LightCalcs` folders never change, and never use SoundCalcs' values (the plugins must coexist). LightCalcs reads no SoundCalcs data.
- No real quantity (`Illuminance`, …) may be produced except by a real `ICalculationEngine`. Synthetic data exists only in the harness (`LightCalcs.Harness/SyntheticFieldEngine.cs`, `ResultQuantity.SyntheticTest`) and is labelled "SYNTHETIC TEST DATA – NOT A LIGHTING RESULT" everywhere it is shown. Never fill in assumed photometry or standard limits as defaults. The EN 1838 limits live only in `Report/En1838.cs` and apply only to zones the user marked as an escape route or open area; there is no verdict without a maintenance factor the user entered. EN 12464-1's required values (Em, U0, UGR) depend on the task, so the user types them per area and the plugin holds none (`Report/En12464.cs`).
- EN 1838 counts direct light only: a change to reflections must leave every emergency result as it was. The standards' texts are copyrighted, so never put them in the repository.
- Engines go in `Compute/` and are chosen only in `JobRunner.DefaultEngine()`; follow the contract in `ICalculationEngine`. They are Revit-free, thread-safe and work only on `CalculationJobInput`. Photometric file readers go in `Photometry/` (implement `IPhotometricFileReader`, register in `PhotometricFileReaders.CreateDefault()`). Revit API code stays in `Revit/` and runs through `RevitApiDispatcher`.
- Plan for the next steps: `docs/roadmap.md`; where things go: `docs/architecture.md`; what changed from SoundCalcs and why: `docs/migration.md`.
