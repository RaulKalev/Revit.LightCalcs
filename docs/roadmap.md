# Roadmap

Ordered next tasks. Each has first steps, the files involved and an acceptance check. The seams they plug into are described in [architecture.md](architecture.md). Rules for all of them: no value is shown unless a real engine produced it; add tests in the same change; run `scripts/selftest.sh`.

## 1. Photometric data models and IES/LDT parsers (done)

`Photometry/IesReader.cs` reads IES LM-63 (1986 to 2019 headers) and `Photometry/EulumdatReader.cs` reads EULUMDAT. `LightDistribution` gives candela at any (C, gamma) and the total flux. `AreaFingerprint` hashes the photometric file's content. Limits, all reported and never guessed around:

- IES type A and B photometry and `TILT=<file>` are refused. `TILT=INCLUDE` factors are kept in the data but not applied.
- The IES ballast-lamp factor is applied up to LM-63-1995 only; later versions use that field for something else.
- A EULUMDAT file with several lamp sets uses the first one, with a warning; choosing another needs UI.
- **C0 is along the luminaire length in IES and across it in EULUMDAT** (`PhotometricData.C0Orientation`). The data keeps the file's own angles; the engine turns an IES by +90 degrees. Which side of the luminaire is C90 (a mirrored or 180 degree error) is not confirmed by DIALux: that needs an asymmetric luminaire DIALux accepts.
- EULUMDAT symmetry 3 is read as planes C270 through C0 to C90. The original format description was not at hand to confirm the order; an implementation found online reads it the same way.

## 2. Direct illuminance calculation engine (done)

`Compute/DirectIlluminanceEngine.cs`: E = sum of I(C, gamma) cos(theta) / d^2 on the horizontal plane, each luminaire split into parts over its luminous opening (needed to match DIALux right under a luminaire), walls as opaque obstacles up to their height. Still open: luminous flux scaling, the maintenance factor and the emergency (battery) factor need new `LuminaireTypeMapping` fields (append-only); glazing lets no light through; the light centre is the family's insertion point.

## 3. Automated mathematical validation (done)

`LightCalcs.Tests/DirectIlluminanceTests.cs` (closed forms) and the harness scenarios `direct_corridor` and `direct_asymmetric` (against values from a separate script). `SyntheticFieldEngine` stays for the rendering invariants.

## 4. DIALux reference-case comparisons (first set done)

Done with DIALux evo 13.2, direct light only: 16 points of a uniform 1000 cd source are in `DirectIlluminanceTests` (within 0.5 %, the rounding of DIALux's display); 24 points of a real emergency luminaire agree within 0.3 % but are checked by hand, because the manufacturer's file is not in the repository. Still to do: an asymmetric luminaire, a wall-mounted one, and the EN 1838 surfaces. The steps below are for those.

First steps:

- Build a small set of DIALux evo scenes that use only direct light (no interreflection: black room, or a calculation with reflectances at zero if DIALux allows), export the luminaire data (IES/LDT) and the grid values.
- Store the reference values as data files with the scene description in `LightCalcs.Tests` (or a `references/` folder), and compare with a stated tolerance per case.
- Add a harness `--references` run that writes a comparison table.

Acceptance: each case within its documented tolerance; differences explained (grid placement, flux, maintenance factor). Until interreflection exists, compare direct illuminance only.

## 5. Revit luminaire integration

First steps:

- Luminaire orientation: `RevitDataCollector` reads `FacingOrientation`, and `HandOrientation` for families that face straight down. Mirrored families and the offset of the light centre from the family origin are not handled. Test the conventions on real families; the "Light turn" column on the Luminaires page is the correction until then.
- Luminaires page: the photometric file and turn per type are in. Still to do: show lumens and symmetry in the table (they are in the tooltip).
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
- **Report text**: the method section describes the direct calculation (`DirectMethodParagraphs`, keep it in step with the engine); the standard is still to be named once EN 1838 is evaluated.
- **`AreaFingerprint` hashes `AnalysisArea.Mode` by its name**: renaming an enum member would mark every area outdated. Do not rename `CalculationMode` members.
- **Defaults**: calculation height 0 m and boundary offset 0.5 m are working defaults, to be confirmed against EN 1838 use when routes are implemented.
- **Experimental IFC wall rebuild** is carried over unchanged from SoundCalcs.
