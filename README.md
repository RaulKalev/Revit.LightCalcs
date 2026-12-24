# LightCalcs

A Revit plugin for lighting calculations, in the RK Tools ribbon tab. The first target is emergency lighting to EN 1838 (escape routes and open areas, from IES/LDT photometry); normal lighting (reflectances, interreflection, uniformity, glare) comes later.

LightCalcs was derived from SoundCalcs, an acoustic (SPL/STI) plugin by the same author. Everything that is not acoustics was kept: the Revit integration, areas, room and wall detection, the calculation grid, the plan viewer, the Revit heatmap, the PDF/CSV report and the headless test setup. The acoustic physics was removed. The two plugins are independent and can be installed side by side; see [docs/migration.md](docs/migration.md).

## Status

**Early version: it calculates emergency lighting (EN 1838:2024, direct light only) and normal room lighting (EN 12464-1, with reflections and UGR).** An area can hold both: the switch on the Run and Grid pages changes between them, and each keeps its own ticked luminaire types, grid, maintenance factor and results. The plan hides the luminaires of the lighting that is not shown, and the 3D view draws them grey and see-through.

**Emergency lighting.** Give each luminaire type its IES or LDT file, and a run gives the horizontal illuminance in lx at every grid point: direct light only, with walls as obstacles and each luminaire calculated in parts over its luminous opening. Checked against DIALux evo 13.2 in the project's test model (24 points with a real emergency luminaire, 16 with a uniform source): within 0.5 %. Escape routes and open areas get a pass or fail on their lowest value, their max : min ratio, the glare limits for each luminaire's height and, for routes, light from at least two luminaires everywhere, with the maintenance factor you enter. High-risk task areas are judged on their working surface by 10 % of the lux you enter for the task and at least 15 lx, a max : min of 10 and twice the glare limits. Equipment (first aid, fire fighting, call points) is judged by 5 lx on its vertical surface: click it in the plan, or mark its families once and every placed piece, also in linked Revit models, is judged on its front; exits, stairs and turns by a luminaire within 2 m and 1 lx on the floor. A stair picked in the model is judged as an escape route on its treads and landings, and a calculation surface you draw or pick (one table, for example) shows its values at its own height without a verdict. The limits were checked against the text of EVS-EN 1838:2025; its other requirements (such as the time to reach the level) are not checked, so have a result reviewed before using it as proof of compliance. There is no separate emergency-mode (battery) flux factor. Results are only as good as the photometric file, which must hold the flux in emergency operation. Loading, picking, calculating, drawing in a view, the Zones page and the PDF report were tried in Revit 2026 with a test model.

**Outdoor areas.** Outdoor work places and car parks (EN 12464-2): average illuminance and uniformity on the ground from direct light, the glare rating RG and the share of light that goes upwards, with lamp posts, tilted luminaires and buildings. See docs/roadmap.md for what is not checked.

**Normal lighting.** A run adds the light reflected by ceiling, walls and floor and gives each room's average illuminance, its uniformity (lowest : average), its UGR by the tabular method, and the highest UGR over the grid points in four viewing directions. The reflectances start at 70 / 50 / 20 % and can be changed. The required values depend on the task, so you enter them from EN 12464-1 or pick one of 28 room types, with the basic values of the 2021 edition (corridors and stairs count on the floor, so set their calculation height to 0 m); an empty field is not checked. Besides the average, uniformity and UGR, the cylindrical illuminance (how well faces are seen) and the averages on walls and ceiling can be required. Desks and other task areas picked on the Zones page are judged with the 0.5 m around them and the floor up to 3 m farther out (the background area), instead of the whole room. A calculation surface shows the values of one place at its own height and leaves the room's verdict alone; a stair picked in the model is calculated on its treads and judged besides the floor. The average is judged only with a maintenance factor. UGR is judged by the tabular method, which the standard's limits are meant for, rounded to a whole number as in DIALux; UGR at points shows where it glares and is for information. Checked against a separate path tracing script and, in the test model with a real emergency luminaire, against DIALux evo 13.2 with reflections: 24 points and the room averages within 1 %, UGR at five points within 0.1. Entering the values, calculating, drawing in a view and the report preview were tried in Revit 2026 with one room of the test model. On the Scenes page luminaires are put in groups and each light scene dims them or switches them off; the results of every scene show at once, without a new run. The Energy page works out the kWh a year and LENI of each room after EN 15193-1 from the hours, controls and standby you enter. Furniture, daylight and glossy surfaces are not modelled.

The next steps are in [docs/roadmap.md](docs/roadmap.md).

## What is in it

- **Areas**: a project holds several areas (rooms, floors, zones), each with its own boundary, walls, luminaires, grid settings and results. Areas are saved per Revit document on the user's computer, can be duplicated, renamed, deleted (with Undo), run one by one or all together, and show whether their results still match their inputs.
- **Rooms from Revit**: *Read rooms* lists the Revit Rooms on the floor of the open plan, from the model and its loaded links. Ticking one makes it part of the area with its name, outline, floor height and walls (columns and shafts are cut out; a room separation line lets light through). The luminaires in the ticked rooms come with them. *Refresh* reads both again after a change, and an open area made from a room follows it.
- **By itself, if you want it**: with *Update automatically* (Luminaires page) the luminaires and the ticked rooms follow every change in Revit; with *Calculate automatically* (Run page) the shown area is calculated again shortly after anything that affects its results changes. Both are off until you tick them, and each works without the other.
- **Walls and rooms**: without Rooms, detail lines in a plan view act as walls; each line style gets a neutral wall type (solid, glazing, door, partition, open). The boundary is split into the rooms its walls form. Walls can also be read from a linked model; rebuilding them from a linked IFC is experimental.
- **Luminaires**: the ones in the ticked rooms are found by themselves (category *Lighting Fixtures* by default), others can be picked in the view; one row per family type with its mounting (ceiling or wall), its photometric file (IES LM-63 or EULUMDAT/LDT) and, for families drawn another way round, a turn of the light distribution. The file is chosen once per type and applies in every area of the project, but not in the next project, where the same family type is another product. *Luminaire library* links a folder of light files: a list to search (identical copies of a file are shown once), and for each luminaire its flux, power, efficacy, colour, sizes, UGR and polar curve; with a folder linked, a type's file is chosen there. *Save on types* writes the file and its product data (manufacturer, name, article number, flux, power, colour temperature) on the family types in the Revit model, as shared parameters it adds itself: schedules can show them, and whoever opens the project next gets the light files from it. A type that does not belong to the lighting (such as the normal luminaires) can be unticked per area. Wall-mounted luminaires can be rotated by dragging in the plan viewer; the rotation is stored in the Revit model.
- **Luminaire groups**: an instance parameter (for example an emergency circuit) splits the luminaires into group A and B; a run can use all or one group.
- **Finding a layout**: for a room with normal lighting, the Layout page finds the fewest luminaires of a type that meet the required values, shows them on the plan and places them in the model when you choose so. You can also try your own number of columns and rows.
- **Calculation grid**: spacing, height above the floor (default 0 m, the floor) and a border kept free of points (default 0.5 m).
- **Viewer, heatmap, report**: the plan viewer, the filled-region heatmap in a Revit plan view and the PDF/CSV report (English or Estonian; plans, room statistics, criteria, value charts) are driven by a quantity registry (illuminance in lx is registered). Zones and their verdicts can be drawn in the Revit view too, with or without the heatmap.
- **Areas in the model**: a project's areas can be stored in the Revit model so a colleague can load them.
- **Seams for the next steps**, stored but not used for calculation: a calculation mode per area.

## Revit compatibility

| Target | Framework | Revit version |
|--------|-----------|---------------|
| net48 | .NET Framework 4.8 | Revit 2024 |
| net8.0-windows | .NET 8 | Revit 2026 |

## How it is used

1. **Model**: read the rooms and tick the ones to calculate (or select the detail lines that outline the area), check the wall types.
2. **Luminaires**: untick the types that do not belong to this lighting, choose each type's IES or LDT file and set its mounting.
3. **Grid**: choose emergency or normal lighting (and for normal lighting the reflectances and required values; the switch also changes the ticks on the Luminaires page), set spacing, calculation height and border, and the group parameter if any.
4. **Layout** (optional, normal lighting): choose the room, luminaire and mounting height, find a layout and place it.
5. **Run**: the checklist shows what is missing or does not fit together.
6. **Results**: heatmaps, the Revit view and the report.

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
Compute/           Engine seam: ICalculationEngine, JobRunner, DirectIlluminanceEngine (direct light), RoomLightingEngine (reflections, UGR)
Domain/            Data models (CalculationJobInput/Output, ResultQuantity, QuantityRegistry, LuminaireInstance, AnalysisArea, CalculationZone, ...)
Photometry/        IES and EULUMDAT readers, photometric data model, intensity lookup; Revit- and Skia-free
IO/                JSON job serialisation, file logger, settings store, project files (areas)
Report/            Report content (room statistics, criteria, plan figures, EN/ET text), Revit- and Skia-free
Report/Pdf/        SkiaSharp painter: PDF pages, the dialog preview and the harness PNGs
Revit/             Revit API helpers (data collector, dispatcher, model storage, compat shims)
UI/                WPF window (MainWindow, MainViewModel, plan viewer, report dialog, themes)
Visualization/     HeatmapMath (shared colour, grid and contour math) ZoneDrawing (zones in Revit, decided without Revit), FilledRegionRenderer and ZoneRenderer (Revit)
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
