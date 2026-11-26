# Roadmap

Ordered next tasks. Each has first steps, the files involved and an acceptance check. The seams they plug into are described in [architecture.md](architecture.md). Rules for all of them: no value is shown unless a real engine produced it; add tests in the same change; run `scripts/selftest.sh`.

## 1. Photometric data models and IES/LDT parsers

First steps:

- Extend `Photometry/PhotometricData.cs` only where a parser needs it (it already holds C-planes, gamma angles, intensity matrix, unit, rated lumens, lamp count, luminous dimensions, symmetry, metadata, and `Validate()`).
- Add `Photometry/IesReader.cs` (IES LM-63-2002, with the 1991 and 1995 variants tolerated) and `Photometry/EulumdatReader.cs`, both implementing `IPhotometricFileReader`; register them in `PhotometricFileReaders.CreateDefault()`.
- Expand symmetry (rotational, one or two planes) to a full matrix or provide an `IntensityAt(c, gamma)` interpolation helper in `Photometry/`.
- Put sample files under `LightCalcs.Tests` (small, hand-made or freely licensed) and keep them out of the plugin DLL.
- Settle what `PhotometricData` is missing before the readers depend on it: the IES photometric type (A, B or C), the candela multiplier, ballast and ballast-lamp factors and `TILT` handling (IES), the EULUMDAT light output ratio (LORL) and downward flux fraction (DFF), multiple lamp sets (EULUMDAT), and the luminous-opening shape (rectangular, circular, …).
- The area fingerprint (`AreaFingerprint`) hashes only the photometric file's path: hash a content hash or a file stamp (size and write time) too, so editing a file marks the areas that use it as changed.

Acceptance: round-trip tests for every symmetry and unit (cd and cd/klm); malformed files give `Invalid`/`ReadFailed` with a message, never an exception; `PhotometricFileReaders.Read` returns `Ok` for the samples; a luminaire type without a file remains "not supported yet"/no photometry. No plugin UI change needed yet.

## 2. Direct illuminance calculation engine

First steps:

- Add `Compute/DirectIlluminanceEngine.cs` implementing `ICalculationEngine` (contract in its doc comment): for each receiver, sum luminaire contributions E = I(c, gamma) cos(theta) / d^2 on the horizontal plane, using `ComputeSource.Position`, `FacingDirection`, `RotationDeg` and the type's photometry.
- Read photometry through `PhotometricFileReaders` once per distinct file, outside the per-receiver loop; luminous flux scaling and the emergency (battery) factor need new `LuminaireTypeMapping` fields (append-only) and `JobInputBuilder.BuildSource` changes.
- Report sources without usable photometry (status `EngineUnavailable` or an exception with a clear message); `RunPreflight` should block earlier with the luminaire names.
- Change `JobRunner.DefaultEngine()` only when the engine passes the validation in task 3.

Acceptance: single luminaire over a point: matches the closed-form value to 1e-9 relative; superposition of two luminaires is the sum; NaN where a point has no value; `Quantities` holds `Illuminance`, `Summaries` are computed, `Engine` and `Status` set; cancellation works. The Run page checklist no longer shows "Calculation not available".

## 3. Automated mathematical validation

First steps:

- A `LightCalcs.Tests` class with analytic cases: point above a luminaire, off-axis angles, Lambertian and a narrow-beam distribution (hand-computed tables), wall-mounted facing, symmetric luminaire pairs.
- Add harness scenarios that run the real engine (not `SyntheticFieldEngine`) on `two_rooms`-style scenes with a stored sample photometry, with checks derived independently of the engine (for example total flux conservation on a large plane for a ceiling luminaire).
- Keep `SyntheticFieldEngine` for the rendering invariants.

Acceptance: tests and harness fail when the cosine law, the inverse-square law or the angle convention is broken on purpose; tolerances are written down.

## 4. DIALux reference-case comparisons

First steps:

- Build a small set of DIALux evo scenes that use only direct light (no interreflection: black room, or a calculation with reflectances at zero if DIALux allows), export the luminaire data (IES/LDT) and the grid values.
- Store the reference values as data files with the scene description in `LightCalcs.Tests` (or a `references/` folder), and compare with a stated tolerance per case.
- Add a harness `--references` run that writes a comparison table.

Acceptance: each case within its documented tolerance; differences explained (grid placement, flux, maintenance factor). Until interreflection exists, compare direct illuminance only.

## 5. Revit luminaire integration

First steps:

- Luminaire orientation, first: only the family's `FacingOrientation` is read today, and `ComputeSource.RotationDeg` is null when the facing is vertical (every ceiling luminaire), so the C-plane orientation of an asymmetric distribution is unknown. Capture the full instance transform (`HandOrientation`/`FacingOrientation`/mirrored, or the transform's BasisX/Y/Z) and the light-centre offset from the family origin in `Revit/RevitDataCollector.cs`, carry them in `Domain/LuminaireInstance.cs` and `ComputeSource` (`JobInputBuilder.BuildSource`), and test the conventions on real families.
- Luminaires page: a photometric file picker per type (`LuminaireTypeMapping.PhotometricFilePath`), showing what the reader found (distribution, symmetry, lumens), with errors inline like the other fields (`FieldHint`).
- Read luminous flux, lamp count and light-loss/emergency factor from Revit family parameters where present, otherwise from the mapping; decide the priority and show the source.
- Add new state in `CaptureArea`/`ApplyArea`, the area fingerprint and `DeepCopy`.
- Check luminaire orientation and mounting conventions on real families (hosted on ceilings, walls, face-based) in Revit.

Acceptance: a Revit session with real families: every picked type shows its photometry or a clear problem; the Run checklist lists missing photometry; the job input carries it. This needs Revit; it cannot be fully tested headless.

## 6. Emergency-lighting routes and calculation areas

First steps:

- Zones page (or section): create `CalculationZone` items (`EscapeRoute` centre line and width, `OpenArea`, `HighRiskTaskArea`); draw and edit them in the plan viewer.
- Trace routes from detail lines or from a linked DWG (`Revit/RevitDataCollector`: read DWG polylines on the Revit thread, convert to project coordinates, store as a copy with `Source`).
- Receiver generation for zones in `Domain/`: points along a route centre line and across its width (EN 1838 route rules), polygon grids for open and task areas; `JobInputBuilder` adds them to the job, tagged by zone.
- Use `AnalysisArea.Mode` to switch the pages and the job between emergency and normal.

Acceptance: unit tests for point generation (counts, spacing, edge strips, bends); harness scenarios with a route through two rooms; the zones survive save/load, copy, "Store in model" and the fingerprint changes when a zone changes.

## 7. Emergency-lighting evaluation and visualization

First steps:

- Evaluation: per-zone criteria on `Illuminance` in `Report/CriteriaEvaluator.cs` (minimum on the route centre line, uniformity max:min, open-area minimum, time-to-level data if modelled), with the clause of EN 1838 named next to each limit.
- Visualization: tune the `Illuminance` registry entry (contour levels, colour range, legend bands) for escape routes; lux spans orders of magnitude (0.5 lx on a route next to 500 lx under a luminaire), so consider non-linear (logarithmic or fixed-step) legend bands and colour mapping for lux (today both are linear between P2 and P98; the range already never goes below `QuantityInfo.MinValue` = 0 lx); show zone outlines and pass/fail in the viewer, in the Revit filled regions and in the report figures.
- Report: a compliance summary per route and area, the luminaire list with photometry source, and the standard and version used.

Acceptance: harness scenarios with synthetic-free real engine output and known pass and fail cases; report pages checked visually as PNGs; limits reviewed by a lighting engineer.

## Later: normal lighting

In this order, each as its own task: surface reflectances (walls, floor, ceiling, in the wall types and area settings); maintenance factor; interreflection (a radiosity engine using `Surfaces`/`Rooms`, chosen by `CalculationMode.Normal`); uniformity and task-area criteria (EN 12464-1) as quantities and criteria; glare (UGR, with observer positions as new job input); optional 3D analysis display in Revit; daylight is out of scope unless decided otherwise.

## Known gaps and follow-ups from the migration

- **A Revit session is needed** to verify: loading in Revit 2024 and 2026 with `deploy/LightCalcs.addin`, the ribbon button, the window, element picking, areas stored in the model, luminaire rotation storage, filled-region drawing, and running next to SoundCalcs. See [migration.md](migration.md).
- **Ribbon icon**: `Assets/LightCalcs.tiff` is the old SoundCalcs icon renamed; it needs lighting-themed art.
- **Estonian harness run**: fixed (the notice has its own header line and the plan legends use the report language) and now part of `scripts/selftest.sh` (`harness-output-et/`).
- **64-bit element ids**: `RevitCompat.GetIdValue` casts element ids to `int` on Revit 2026 (where `ElementId.Value` is a `long`), and `LuminaireInstance.ElementId` / `ComputeSource.ElementId` are `int`. Large ids would be truncated; move these to `long` (append-only JSON: old files hold ints, which still load).
- **Filled-region types accumulate**: every render with a new value range creates new `LightCalcs_…` filled-region types (their names carry the range) and unused ones are never purged. Add a purge of plugin types no longer used by any region (in `Visualization/FilledRegionRenderer.cs`, inside the render or clear transaction).
- **Build warnings**: four CS0618 warnings in `Revit/RevitCompat.cs` (obsolete Revit API use, present before the migration).
- **Code signing**: the SoundCalcs README mentioned a signed DLL; no signing step is configured here.
- **Report text**: the method section in `Report/ReportText.cs` (English and Estonian) says that no lighting engine is included in this version; `ReportBuilder.AddMethod` drops that paragraph when an area has values from a real engine, but the engine's own method, standard and photometry source still have to be written (`TODO(engine)` at `AddMethod`).
- **`AreaFingerprint` hashes `AnalysisArea.Mode` by its name**: renaming an enum member would mark every area outdated. Do not rename `CalculationMode` members.
- **Defaults**: calculation height 0 m and boundary offset 0.5 m are working defaults, to be confirmed against EN 1838 use when routes are implemented.
- **Experimental IFC wall rebuild** is carried over unchanged from SoundCalcs.
