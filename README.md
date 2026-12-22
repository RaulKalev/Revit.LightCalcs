# LightCalcs

A Revit plugin for lighting calculations, in the RK Tools ribbon tab. The first target is emergency lighting to EN 1838 (escape routes and open areas, from IES/LDT photometry); normal lighting (reflectances, interreflection, uniformity, glare) comes later.

LightCalcs was derived from SoundCalcs, an acoustic (SPL/STI) plugin by the same author. Everything that is not acoustics was kept: the Revit integration, areas, room and wall detection, the calculation grid, the plan viewer, the Revit heatmap, the PDF/CSV report and the headless test setup. The acoustic physics was removed. The two plugins are independent and can be installed side by side; see [docs/migration.md](docs/migration.md).

## Status

**This is a foundation, not a lighting calculator.** There is no lighting calculation engine and no EN 1838 evaluation. IES and LDT files can be read by the code, but the window has no place to choose one yet. Run is blocked with the notice "Calculation not available", and the plugin never shows a lighting value it did not calculate. What works is the set-up around the calculation: areas, walls and rooms, luminaire picking, the calculation grid, the Run checklist, and the viewer, Revit heatmap and report code that will show results once an engine exists. That code has only been exercised with clearly labelled synthetic test data in the headless harness. Nothing has been tested inside Revit yet (loading the add-in, the window, picking elements, saving areas in the model, drawing in a view). The next steps are in [docs/roadmap.md](docs/roadmap.md).

## What is in it

- **Areas**: a project holds several areas (rooms, floors, zones), each with its own boundary, walls, luminaires, grid settings and results. Areas are saved per Revit document on the user's computer, can be duplicated, renamed, deleted (with Undo), run one by one or all together, and show whether their results still match their inputs.
- **Walls and rooms**: detail lines in a plan view act as walls; each line style gets a neutral wall type (solid, glazing, door, partition, open). The boundary is split into the rooms its walls form. Walls can also be read from a linked model; rebuilding them from a linked IFC is experimental.
- **Luminaires**: pick family instances (category *Lighting Fixtures* by default); one row per family type with its mounting (ceiling or wall). Wall-mounted luminaires can be rotated by dragging in the plan viewer; the rotation is stored in the Revit model.
- **Luminaire groups**: an instance parameter (for example an emergency circuit) splits the luminaires into group A and B; a run can use all or one group.
- **Calculation grid**: spacing, height above the floor (default 0 m, the floor) and a border kept free of points (default 0.5 m).
- **Viewer, heatmap, report**: the plan viewer, the filled-region heatmap in a Revit plan view and the PDF/CSV report (English or Estonian; plans, room statistics, criteria, value charts) are driven by a quantity registry (illuminance in lx is registered). With no engine they show nothing.
- **Areas in the model**: a project's areas can be stored in the Revit model so a colleague can load them.
- **Seams for the lighting work**, all stored or declared but not used for calculation: IES and LDT readers with intensity lookup (`Photometry/`), a photometric file path per luminaire type, calculation zones and a calculation mode per area, and the documented engine interface `Compute/ICalculationEngine.cs`.

## Revit compatibility

| Target | Framework | Revit version |
|--------|-----------|---------------|
| net48 | .NET Framework 4.8 | Revit 2024 |
| net8.0-windows | .NET 8 | Revit 2026 |

## How it is used (today)

1. **Model**: choose the linked model, select the detail lines that outline the area, set the wall types.
2. **Luminaires**: pick the luminaires and set each type's mounting.
3. **Grid**: set spacing, calculation height and border, and the group parameter if any.
4. **Run**: the checklist shows what is missing or does not fit together. Today it always ends with "Calculation not available".
5. **Results**: heatmaps, the Revit view and the report, once an engine has produced results.

## Building

Requirements: Visual Studio 2022 or the .NET SDK 8 or newer, on Windows. The Revit API comes from NuGet packages (`Nice3point.Revit.Api.*`, 2024.3.30 for net48 and 2026.4.0 for net8.0-windows), so Revit does not have to be installed to build.

```powershell
dotnet build LightCalcs.csproj -c Release
```

Output: `bin\Release\net48\LightCalcs.dll` (Revit 2024) and `bin\Release\net8.0-windows\LightCalcs.dll` (Revit 2026), in the project folder. The Release DLL is self-contained (dependencies and the native SkiaSharp library are embedded). The project has no custom output path and no post-build copy; an earlier README mentioned a OneDrive `DevDlls` folder, which does not exist in the code.

## Installing in Revit

1. Build, then take the DLL that matches the Revit version.
2. Copy `LightCalcs.dll` and `deploy/LightCalcs.addin` into the same add-ins folder, for example `%AppData%\Autodesk\Revit\Addins\2024\` or `...\2026\`. `<Assembly>` in the manifest is relative to the manifest.
3. Start Revit. A "Light Calcs" button appears in the **RK Tools** tab, panel **Tools**.

`deploy/LightCalcs.addin` has its own AddInId. Never copy SoundCalcs' manifest or reuse its AddInId; Revit refuses to load a second add-in with an AddInId it has already seen. No code signing is configured in the project (the SoundCalcs README said its DLL was signed with a certificate; that step is not in this repository).

## Verifying changes

The job building, both heatmap renderers and the report can be tested without Revit:

```bash
scripts/selftest.sh   # unit tests, XAML checks, plugin compile check, scenario harness with PNGs (English and Estonian report)
```

See [TESTING.md](TESTING.md).

## Project structure

```
Commands/          Revit IExternalCommand entry point (LightCalcsCommand)
Compute/           Engine seam: ICalculationEngine, JobRunner, UnavailableEngine (no lighting engine yet)
Domain/            Data models (CalculationJobInput/Output, ResultQuantity, QuantityRegistry, LuminaireInstance, AnalysisArea, CalculationZone, ...)
Photometry/        IES and EULUMDAT readers, photometric data model, intensity lookup; Revit- and Skia-free
IO/                JSON job serialisation, file logger, settings store, project files (areas)
Report/            Report content (room statistics, criteria, plan figures, EN/ET text), Revit- and Skia-free
Report/Pdf/        SkiaSharp painter: PDF pages, the dialog preview and the harness PNGs
Revit/             Revit API helpers (data collector, dispatcher, model storage, compat shims)
UI/                WPF window (MainWindow, MainViewModel, plan viewer, report dialog, themes)
Visualization/     HeatmapMath (shared colour, grid and contour math) and FilledRegionRenderer (Revit)
Assets/            Ribbon icon
deploy/            Revit add-in manifest
docs/              architecture, migration, roadmap, design
scripts/           selftest.sh, xamlcheck.py
LightCalcs.Tests/ LightCalcs.Harness/ LightCalcs.CompileCheck/   side projects (not part of the plugin DLL)
```

More in [docs/architecture.md](docs/architecture.md).

## Documentation

| File | Content |
|------|---------|
| [docs/architecture.md](docs/architecture.md) | Folder boundaries, data flow, persistence, where each future capability goes |
| [docs/migration.md](docs/migration.md) | What was copied, renamed, removed and kept; identifiers changed; decisions; verification report; acceptance criteria |
| [docs/roadmap.md](docs/roadmap.md) | Ordered next tasks and known gaps |
| [docs/design.md](docs/design.md) | UI design language |
| [TESTING.md](TESTING.md) | Headless tests, the harness, scenarios |

## Dependencies

| Package | Purpose |
|---------|---------|
| Costura.Fody | Merges NuGet DLLs into the single output assembly |
| MaterialDesignThemes | WPF UI styling |
| Newtonsoft.Json | JSON for jobs, areas and settings |
| ricaun.Revit.UI | Ribbon registration helper |
| SkiaSharp (+ Views.WPF) | Plan viewer drawing, report pages and PDF |
| Nice3point.Revit.Api.* | Revit API reference assemblies |
