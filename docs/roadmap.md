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

`Compute/DirectIlluminanceEngine.cs`: E = sum of I(C, gamma) cos(theta) / d^2 on the horizontal plane, each luminaire split into parts over its luminous opening (needed to match DIALux right under a luminaire), walls as opaque obstacles up to their height. Values are multiplied by the area's maintenance factor. Still open: luminous flux scaling and an emergency (battery) factor per luminaire type; glazing lets no light through; the light centre is the family's insertion point, or the lower edge of the body of a pendant (a luminaire not on a wall that reaches more than 0.2 m below its insertion point: `JobInputBuilder.LightPosition`, body read in `RevitDataCollector.BodyBelowM`). The insertion point still gives the ceiling height.

## 3. Automated mathematical validation (done)

`LightCalcs.Tests/DirectIlluminanceTests.cs` (closed forms) and the harness scenarios `direct_corridor` and `direct_asymmetric` (against values from a separate script). `SyntheticFieldEngine` stays for the rendering invariants.

## 4. DIALux reference-case comparisons (first set done)

Done with DIALux evo 13.2, direct light only: 16 points of a uniform 1000 cd source are in `DirectIlluminanceTests` (within 0.5 %, the rounding of DIALux's display); 24 points of a real emergency luminaire agree within 0.3 % but are checked by hand, because the manufacturer's file is not in the repository. Still to do: an asymmetric luminaire, and a wall-mounted one (the EN 1838 surfaces are under 7). The steps below are for those.

First steps:

- Build a small set of DIALux evo scenes that use only direct light (no interreflection: black room, or a calculation with reflectances at zero if DIALux allows), export the luminaire data (IES/LDT) and the grid values.
- Store the reference values as data files with the scene description in `LightCalcs.Tests` (or a `references/` folder), and compare with a stated tolerance per case.
- Add a harness `--references` run that writes a comparison table.

Acceptance: each case within its documented tolerance; differences explained (grid placement, flux, maintenance factor). Until interreflection exists, compare direct illuminance only.

## 5. Revit luminaire integration

First steps:

- Luminaire orientation: `RevitDataCollector` reads `FacingOrientation`, and `HandOrientation` for families that face straight down. Mirrored families and the offset of the light centre from the family origin are not handled. Test the conventions on real families; the "Light turn" column on the Luminaires page is the correction until then. When a light file is chosen, `Domain/LightDirection.cs` sets the turn by the long side of the family's body and of the file's luminaire, and the Run checklist names types where they lie across each other (also those saved before; Refresh reads the bodies' sizes).
- Luminaires page: the photometric file and turn per type are in. Still to do: show lumens and symmetry in the table (they are in the tooltip). A luminaire with several light parts (a pendant that lights up and down) names a file for each (`Photometry/LightFileParts.cs`, the + button); equal parts are placed on the family's luminous surfaces or side by side along the long one, parts that differ (up and down) stay in the middle (`Domain/LuminousFace.cs`). The luminous surface is the lowest face of the family's body, or what its frame leaves open; the light of every ceiling luminaire is in its middle. The checklist points out a "Name (2)" file of the same product in the folder, which may be the second part or only a copy.
- Read luminous flux, lamp count and light-loss/emergency factor from Revit family parameters where present, otherwise from the mapping; decide the priority and show the source.
- Add new state in `CaptureArea`/`ApplyArea`, the area fingerprint and `DeepCopy`.
- Check luminaire orientation and mounting conventions on real families (hosted on ceilings, walls, face-based) in Revit.

Acceptance: a Revit session with real families: every picked type shows its photometry or a clear problem; the Run checklist lists missing photometry; the job input carries it. This needs Revit; it cannot be fully tested headless.

## Rooms from Revit (done)

`Revit/RevitRoomReader.cs` lists the Rooms on the active plan's floor (open model and loaded links, the plan's phase, no secondary design options) and reads the ticked ones at the wall faces. `Domain/ModelRoom.cs` turns them into boundary polygons and wall groups; `RoomPolygon.ModelRoomKey` is what Refresh reads again. A Revit room is never split by the walls in it, and several rooms share one point grid. Known limits:

- A door or wall opening counts as closed: the room's edge follows the wall across it. Only room separation lines let light through. A room enclosed by nothing but such lines gets them as solid walls ("Room outline without walls" in the walls table), because they are drawn like this where the walls are in a linked IFC; the Run checklist says so until the user changes the row.
- Walls that are not room bounding, and furniture, are not read; *Detect walls* adds the walls.
- MEP Spaces and the spaces of a linked IFC are not read.
- Luminaires come from the open model, and from a link once the user ticks it on the Luminaires page (`AnalysisArea.LuminaireLinks`). None is ticked by itself, because a luminaire is often in two models (copied, or a placeholder in the architect's); the Run checklist warns when a linked one stands within 0.1 m of another. They are told apart by `LuminaireInstance.Key`, not by element id. A link that is not loaded keeps its luminaires as read last. A rotation made in the viewer for a linked luminaire stays in LightCalcs (`AimKeptHere`): a link cannot be written to. Links inside links and linked IFC files (their luminaires are no family instances) are not read. Not tried in Revit yet.
- `Domain/RoomLuminaires.cs` decides which are in a room: over its floor area or within 0.05 m of its edge, not below the floor, and with no other room's floor in between. Above a room without rooms in the next storey, that storey's luminaires are taken too; the Run checklist warns about the other level.
- A luminaire of the rooms cannot be left out one by one, only by type (the *Use* tick) or with the group filter.
- Still to do: one area per room.

## 6. Emergency-lighting routes and calculation areas (done)

The Zones page adds escape routes (detail lines along the middle, plus a width) and open areas (the whole boundary, or detail lines around it). `Domain/ZoneGeometry.cs` places the points on the floor, at most 0.25 m apart and on the edges of the evaluated part. High-risk task areas (detail lines around them, the height of the working surface and what the task needs in normal lighting) get their points at that height, in the middle of equal cells as task areas do: a machine often stands against a wall, and a point on its edge would lie in the wall. Still to do:

- Trace routes from a linked DWG; draw and edit routes in the plan viewer; follow detail lines that move (Refresh does not read them again).

## 7. Emergency-lighting evaluation and visualization (done)

`Report/En1838.cs` judges by EN 1838:2024 (EVS-EN 1838:2025):

| | Evaluated part | Minimum | Max : min |
|---|---|---|---|
| Escape route | without 1/4 of the width on each side up to 2 m wide, without 0.5 m on each side when wider | 1 lx (5.1.1) | 40 : 1 along the centre line (5.1.2) |
| Open area | without a 0.5 m border | 0.5 lx (5.2.1) | 40 : 1 over the evaluated part (5.2.2) |
| High-risk task area | the whole working surface | 10 % of what the task needs, at least 15 lx (5.3.2) | 10 : 1 (5.3.3) |

The rules were checked against the text of EVS-EN 1838:2025 (chapter 4, 5.1, 5.2 and annex B) on 2026-12-22. It confirmed the limits, clauses and borders, direct light only (chapter 4) and a point spacing finer than annex B asks for; it corrected the ratio of a route, which counts along its centre line only. The standard is copyrighted: keep its text and file out of the repository. The 2013 edition differs: 1 lx on the centre line and 0.5 lx over the middle half.

Also judged:

- **Glare** (5.1.3, 5.2.3, table 3): every luminaire that lights at least one point of the zone, its highest intensity between 60° and 90° from the room's vertical in all directions, against the limit for its height above the floor. Not multiplied by the maintenance factor, because a new luminaire glares most. A high-risk task area allows twice as much (5.3.4).
- **Two luminaires** (5.1.8, routes only): at each point the strongest luminaire is left out; the point is dark when less than 0.01 lx is left. The standard gives no number, so 0.01 lx (the smallest value shown) is LightCalcs' own choice and the lowest value left is always reported.

- **Equipment** (4.2: first aid, fire fighting, call points, aids for disabled people, door releases): one point at its height on the vertical surface, in the direction it faces, at least 5 lx. Clicked in the plan, or read from the families the user marked (`Domain/SafetyEquipment.cs`): then the point is in the middle of the front.
- **Stairs** (`Domain/StairGeometry.cs`, *Pick stairs*): treads and landings are read from the picked stair (host, linked or IFC) as faces that look up. When the click hits a linked drawing or something drawn over the stair, the stair is looked for under the click in the open model and its links (*Pick tables* does the same for furniture). They are judged as an escape route on the treads instead of the floor: points on each front edge and in the middle of each tread, over the middle half of the width, 1 lx, 40 : 1 on the centre line, two luminaires, and table 3 at every angle (5.1.3). The stair shades itself and the floor: every step counts as a closed box one riser high (`StairShade`). Points of the grid, a route or an open area that fall on a step less than 2 m above the floor (LightCalcs' own choice) are calculated on the step, because nobody walks on the floor under it. A luminaire of the next level counts only when it hangs over the stair. `scripts/stairs_reference.py` works out the same values separately.
- **Calculation surfaces** (`ZoneKind.General`): a drawn or picked place, such as one table, at its own height. EN 1838 has no requirement for it, so it shows values and never a verdict.
- **Places** (4.2: exits, stairs, level changes, turns, crossings): one point on the floor. The standard gives no number. Raul's decision (2026-12-22): both a luminaire that lights the place within 2 m in plan (what "near" means in 4.2) and at least 1 lx, as on a route.

A result saved by an earlier version lacks the first two and is not judged until it is calculated again.

No verdict without a maintenance factor, which has to cover the light lost at the end of the battery's duration too. The engine multiplies every value by it.

Compared by hand with DIALux evo 13.2 (Eaton file, not in the repository, factor 1; lx):

| | LightCalcs, evaluated part | DIALux | LightCalcs, centre line | DIALux |
|---|---|---|---|---|
| 16 m corridor, route | 1.92 | 1.87 | 1.95 | 1.96 |
| L-shaped corridor, route | 1.42 | 1.19 | 1.47 | 1.55 |
| 10 x 8 m room, open area | 2.35 | 2.41 | | |

DIALux 13.2's "middle area" fits the full 2 m width better than the 2024 band, and its points stop short of the ends, so these are not expected to agree closely. The same values from a separate script on a 0.05 m grid agree within 1 %.

Still to do:

- The Revit view holds the drawing of one area at a time: drawing another area in the same view replaces it.
- A colour scale for lux that is not linear (0.5 lx on a route next to much brighter spots).
- Winders and curved stairs: a tread is read as it is in the model, but its two edges are taken along its longer side, so its points are a little off the walking line.
- Equipment in linked IFC files read from the model (families are), exits read from the model instead of clicked, and corridors from lift doors to the nearest route.
- Internally lit safety signs as the second luminaire in areas up to 8 m² (5.1.8); such a route fails now and the report says why.
- A route across an open area that is not marked out: at least 2 m wide, without 0.5 m at its start and end (5.2.1). LightCalcs evaluates its ends too, which is stricter.
- A reminder that rooms over 60 m² need open-area lighting (5.2.1).
- Shown as facts of the luminaires, not calculated: the level after 5 s and 60 s (0.5 s or permanent on a high-risk task area), 1 h duration (there as long as the danger lasts), no stroboscopic effects, colour rendering of at least 40.
- Limits reviewed by a lighting engineer.

## 8. Normal lighting, EN 12464-1 (calculation, results and report done)

`Compute/RoomLightingEngine.cs`: the direct light of section 2 plus the light reflected by the room's surfaces (`RoomRadiosity`), and UGR (CIE 117) at every grid point in four directions. `Report/En12464.cs` compares each room's average, uniformity and UGR (tabular method) with the values the user entered. Checked against closed forms and a separate path tracer (`scripts/room_reference.py`). One room of 40 x 25 m with 130 luminaires and 3900 points takes about 5 s, 32 rooms of 6 x 4 m with 128 luminaires about 26 s (4 cores).

Compared by hand with DIALux evo 13.2 (test model T1 to T6, Eaton emergency luminaire whose file is not in the repository, 70 / 50 / 20 %, factor 1, on the floor):

- 24 points: within 0.8 %.
- Room averages: within 0.9 %. The lowest : average ratios differ by up to 0.04 (0.63 in DIALux, 0.61 in LightCalcs in T1), because the two programs place their points differently.
- UGR at eye height 1.2 m, four directions, DIALux / LightCalcs: T1 (5; 5) 28.0 / 28.1, T1 (3; 5) 21.4 / 21.3, T2 (4; 9) 27.1 / 27.2, T3 (5; 19.5) 29.7 / 29.6, T4 (19; 13.5) 15.8 / 15.7. DIALux shows "> 30" above 30; LightCalcs was above 30 at those four points too.
- This needed one change. CIE 147 rates luminous areas under 0.005 m² by their intensity alone, and with that rule LightCalcs was 2 to 6 lower at these points. DIALux does not use it, so LightCalcs no longer does. Larger luminaires are not affected.

Tried in Revit 2026 with one room (T4): entering the values, the checklist, calculating, the illuminance and UGR plans, drawing in a view, the report preview, and reopening the window.

Choices to confirm: the starting reflectances 70 / 50 / 20 %; UGR is given for new luminaires, without the maintenance factor, and 10 stands for everything below; zones (EN 1838) are left out of a normal lighting area.

**Room types** (`Domain/RoomProfiles.cs`): 28 rows with Em, U0, UGR and the cylindrical, wall and ceiling values, filled in only when the user picks one. All 28 rows were checked on 2026-12-23 against EVS-EN 12464-1:2021 and agree, and so do the steps and uniformity of the surroundings and the uniformities of 0.1. Corridors, stairs and lift lobbies (`RoomProfile.OnFloor`) count on the floor; the window says so when the height is not 0. The cylindrical illuminance is taken at 1.2 m sitting or 1.6 m standing, while the one eye height field also serves UGR (1.7 m standing). First read on 2026-12-22 from public copies:

- [Aura Title, tables of EN 12464-1:2021](https://www.aurataitle.com/wp-content/uploads/2023/05/Normative-interne-1.pdf): all rows.
- [Performance in Lighting](https://performanceinlighting.com/ww/en/en-12464-1): the office rows agree. The other rows have one source.
- [Sonel](https://sonel.pl/en/knowledge-centre/press-articles/illuminance-measurements/en-12464-12021-key-lighting-requirements-for-indoor-work-places): the steps and uniformity of the surroundings, the background area, and the heights and uniformity of the cylindrical illuminance.

Boards, bookshelves and loading ramps are left out, because their values are not horizontal ones over a room. The higher values for demanding work, and the lower wall value for small offices, are not offered: type them in.

**Task areas** (`Domain/TaskArea.cs`, Zones page): an outline with points in the middle of cells of at most 0.25 m, at its own height, and the 0.5 m around it. In a room with task areas Em and U0 are judged there and not over the whole room. The surroundings need one step less light than the task (750 to 500, 500 to 300, 300 to 200, 200 to 150 lx, else the same) and a uniformity of 0.4; between two steps the lower one counts. The **background area** (5.3.5) is the floor of the room from there up to 3 m farther out, without other task areas and their surroundings; it needs a third of what the surroundings need and a uniformity of 0.1 (5.3.6). Read in EVS-EN 12464-1:2021 on 2026-12-24. LightCalcs' own choices, where the standard leaves them open: the third is taken of the required value, as in the examples of annex C; the points are at most 0.43 m apart (the grid formula for an area 3 m wide); the strip along the walls that may be left out is calculated too, which is stricter; the 3 m are the least the standard allows. All background areas of a room share one grid on its floor, so many desks cost little. A result of an older version has no background area, and a room with task areas gets no pass until it is calculated again.

**Calculation surfaces and stairs** (`TaskAreaKind.Surface`, `Stairs`, same page): only a task area takes over the judging of the room. A surface, such as one table at its own height, has no surroundings, takes no values from the room and is judged only by values the user types for it. Stairs are calculated on their treads and landings and judged by the room's values, while the floor is judged as before. The stair keeps direct light off its own treads; reflected light and the floor under it are calculated as if there were no stair. Treads above the room's ceiling are left out, said in the report, and then there is no verdict on the stair. A run of an outdoor area has the same two, with direct light only.

**Cylindrical illuminance** is taken at the grid points at eye height, **walls** and **ceiling** as averages over their patches, each with a uniformity of at least 0.1 where a value is required. All walls of a room count together. Checked against `scripts/room_reference.py areas`: walls and ceiling within 0.9 %, cylindrical within 0.6 %, a desk and its surroundings within 0.1 %.

Still to do, in this order:

- Try in Revit: rooms read from Revit Rooms and several rooms in one normal lighting area, and saving the PDF.
- Compare with DIALux in a normal office: large luminaires, higher light levels (the comparison below used one small emergency luminaire).
- Reflectance per wall type, ceiling heights read from Revit.
- Faster runs with many small rooms.

Daylight is out of scope unless decided otherwise.

## Finding a layout (done in the window and through the automation)

The Layout page finds the fewest luminaires of one type, in even rows along the longest wall, that meet a room's required average (in the room or its task areas), uniformity, cylindrical, wall and ceiling values. Every layout is calculated with the same engine as a run (`Compute/LayoutSearch.cs`), so its values are the ones a run gives after placing. Things to know:

- UGR is shown and judged but does not steer the search: adding luminaires does not lower it.
- One type, one height and one grid per room; no mix of types and no search for the type.
- Emergency lighting is not searched: its luminaires follow routes, exits and equipment, not a grid.
- `Revit/LuminairePlacer.cs` places level-based, work-plane-based (on the ceiling, also a linked one) and ceiling-hosted families. Others are refused with the reason, and the layout is still calculated. The face of a ceiling without a thickness (Revit's "Basic Ceiling") looks up also from below, so a face-based luminaire on it is flipped to hang down. Tried in Revit 2026 on ceilings with and without a thickness and, for face-based families, on a linked one: recessed, surface-mounted (also turned) and pendant luminaires give the values shown before placing.
- A type that no area has yet gets the light turn that lays its light along the family's body, when the search tries it in the model. The turn of a type in use is not changed; the page says when the two do not match.

## Light scenes and dimming (done, not tried in Revit yet)

The Scenes page of normal lighting puts luminaires in groups (by type, by a parameter, or picked) and gives each scene a level per group. The user names and sets both; there are no default scenes or levels.

- A run stores what each group gives alone, with its reflected light (`CalculationJobOutput.GroupLights`). Light adds up, so `Compute/SceneMixer.cs` makes any scene at once from these shares and the result does not go out of date when a level changes. The harness compares each scene with a full calculation of dimmed luminaires.
- A level is the share of luminous flux. It is not the dimmer's control signal and not the power, which depend on the driver.
- UGR in a scene is worked out at the points and is for information. The tabular method, which the limits of EN 12464-1 are meant for, assumes all luminaires alike and at full light, so a scene has no verdict on glare.
- A scene can have its own required average, which the user types. It is judged as the room is: on the task areas where there are any, and only with a maintenance factor.
- The area's own results, plans and verdicts stay those of full light. A scene chosen in the window is shown in the plan and the 3D view.
- Changed groups need a new run only when luminaires that were calculated together now have different levels.
- Not there: scenes for emergency lighting, colour temperature, daylight control, scenes through the automation, drawing a scene in a Revit view.

## Lighting energy (done)

The Energy page of normal lighting gives the kWh a year and LENI of each room after EN 15193-1:2017+A1:2021, method 1 with a yearly time step. `Domain/EnergyUse.cs` holds the settings and the numbers from the standard (hours by building type, table B.2; standby, B.1; occupancy, annex E; constant light, annex G), `Report/EnergyAssessment.cs` the calculation.

- Nothing is filled in by itself. The hours must be typed or picked by building type; what is left empty saves nothing and adds nothing. The standard's standby values count only when ticked. The standard sets no limit for LENI, so there is no verdict.
- The installed power is that of the light files. A type whose file gives none must have its power typed, otherwise there is no result.
- The settings hold for the whole area. Rooms that are used differently go into areas of their own. The batteries' charging power is divided among the rooms by floor area.
- The result is worked out from the last run's rooms and luminaires, so a change of the settings needs no new run and `AreaFingerprint` does not hash them.
- Light scenes: the standard has no rule for them. With a share of the time typed per scene, a second value beside the standard's takes the power in proportion to the light. Real drivers use a little more at low levels.
- Not there: the daylight factor FD (the user can type one; calculating it goes with the daylight step), monthly or hourly steps, a building's total over several areas, the automation.

## Outdoor areas, EN 12464-2 (done, tried in Revit 2026)

An area can hold the lighting of an outdoor work place or car park: Outdoor in the switch on the Grid and Run pages. `Compute/ExteriorLightingEngine.cs` gives the horizontal illuminance from direct light, the glare rating RG at every grid point in eight directions and the share of the light that goes upwards (RUL). `Report/En12464Part2.cs` compares them with the values the user picked or typed.

- **Boundary.** Detail lines outline the area; they are a wall or a fence only when their line style gets a height (`JobInputBuilder.IsAreaOutline`), so a lamp post beside the area lights it. Closed wall outlines inside it are buildings: they are cut out and shade light up to their height. A wall without a height shades at any height; the checklist warns about it.
- **Luminaires.** A type can have a tilt (0 = straight down, 90 = level) towards its front and a height of the light above its insertion point, for a lamp post inserted at its foot. All levels light the ground.
- **Required values** (`Domain/ExteriorProfiles.cs`): rows from EVS-EN 12464-2:2025, checked against its text on 2026-12-23, filled in only when the user picks one. The environmental zone E0 to E4 limits the light upwards and is the user's choice as well.
- **Task areas** are judged as in rooms, with 2 m around them. In an area that has them Em and U0 are not judged over the whole area.
- **RG** is for new luminaires, takes the surroundings' veiling light from the area's average and the ground's reflectance (15 % to start with, the standard's value when it is not known), and counts a light closer than 1.5° to the line of sight as if it were at 1.5°.
- Checked against `scripts/exterior_reference.py`, which shares no code with the plugin: a car park with a building and nine tilted luminaires, 285 points. The average agrees within 0.1 %, and 95 % of the points within 0.1 % in lux and 0.3 in RG. The largest differences, 2.8 % and 1.0 RG, are at the edge of a shadow and close to a line of sight.

Not there:

- Light on neighbouring properties and windows, the luminaires' intensity towards them, the luminance of facades and signs, and the threshold increment for traffic. The window and the report say that they are not checked.
- Light reflected by facades and the ground, slopes, trees and vehicles; vertical illuminance (charging displays); the diversity Ud.
- Setting up an outdoor area through the automation (one made in the window can be run and read), light scenes, energy and automatic layouts outdoors.
- Street lighting (EN 13201). The standards are missing.

## Luminaire library (first part done)

- The user links one folder of light files (`PluginSettings.LuminaireLibraryFolder`, the same in every project). `Report/LuminaireLibrary.cs` reads the IES and LDT files in it and its subfolders in the background (about 4 ms a file) and keeps them until Revit closes. Files that are there are never changed.
- What a file does not say stays empty; without a name the file's name is shown. The makers fill the files in unevenly: some give only their own name.
- UGR in the data sheet is the tabular method in a 4H × 8H room, reflectances 70 / 50 / 20 %. The luminaire's own size is read from LDT files only; IES files have none.
- A light file belongs to the project it was chosen in: the families are general ("Round : Recessed"), so the next project starts without files and only keeps the mounting. Settings from before this rule name no project, so their files are not offered; the areas have theirs.
- The file can also be kept on the family type in the model (`Revit/TypeParameterStorage.cs`): shared type parameters with fixed GUIDs (`Report/TypeParameters.cs`), bound to the luminaire category from a temporary shared parameter file, so that the user's own file is neither needed nor changed. No family is edited. The path starts at the linked folder, which can be elsewhere on another computer. Order: what was chosen in the project's areas, then on this computer for the project, then the type's own; a difference is shown and never settled by itself. The office's own parameters (manufacturer, model, power as text) are left alone: people fill them in by hand.
- New light files: *Find on the web…* opens DIAL's public Luminaire Finder in the user's own browser with what is in the search field. While the library window is open, the downloads folder is looked at every 2 s; LDT and IES files (also inside a ZIP) that came since are offered, and *Add to library* copies them unchanged into the maker's subfolder (`Report/LightFileImport.cs`). *Add files…* and dropping files on the window do the same for files from any maker's site. The plugin itself sends no request to the site and reads none of its pages: DIAL offers no public interface and its terms do not say whether a program may search and download. A search inside the plugin needs DIAL's written permission first.
- Next: a product of the library points to a Revit family and mounting, so that the plugin can make the project's type from it.

## Known gaps and follow-ups from the migration

- **A Revit session is needed** to verify: loading in Revit 2024 and 2026 with `deploy/LightCalcs.addin`, the ribbon button, the window, element picking, areas stored in the model, luminaire rotation storage, filled-region drawing, and running next to SoundCalcs. See [migration.md](migration.md).
- **Ribbon icon**: done; `Assets/Icon-Light.tiff` and `Assets/Icon-Dark.tiff` are picked by Revit's theme (`App.cs`).
- **Estonian harness run**: fixed (the notice has its own header line and the plan legends use the report language) and now part of `scripts/selftest.sh` (`harness-output-et/`).
- **64-bit element ids**: `RevitCompat.GetIdValue` casts element ids to `int` on Revit 2026 (where `ElementId.Value` is a `long`), and `LuminaireInstance.ElementId` / `ComputeSource.ElementId` are `int`. Large ids would be truncated; move these to `long` (append-only JSON: old files hold ints, which still load).
- **Filled-region types accumulate**: every render with a new value range creates new `LightCalcs_…` filled-region types (their names carry the range) and unused ones are never purged. Add a purge of plugin types no longer used by any region (in `Visualization/FilledRegionRenderer.cs`, inside the render or clear transaction).
- **Build warnings**: four CS0618 warnings in `Revit/RevitCompat.cs` (obsolete Revit API use, present before the migration).
- **Code signing**: the SoundCalcs README mentioned a signed DLL; no signing step is configured here.
- **Report text**: the method section describes the calculation that ran (`Report/ReportText.cs`, keep it in step with the engines); the zone part names EN 1838:2024 (`ZonesNote`, `ZoneMethodParagraphs`).
- **`AreaFingerprint` hashes `AnalysisArea.Mode` by its name**: renaming an enum member would mark every area outdated. Do not rename `CalculationMode` members.
- **Defaults**: calculation height 0 m and boundary offset 0.5 m are working defaults of the room grid; zones do not use them.
- **Experimental IFC wall rebuild** is carried over unchanged from SoundCalcs.

### Room-by-room report

The default report layout (`ReportLayout.RoomByRoom`) has the pages a DIALux evo report has, in LightCalcs' own look: cover with a picture, contents, contacts, description, pictures, summary, luminaire list, product data sheets (data, polar curve, UGR table), and per storey each room's summary, luminaire layout plan, calculation objects and working plane (false colours, value chart, UGR), then criteria, method and glossary. `ByArea` is the earlier report.

- **UGR table** (`Compute/GlareTable.cs`): the tabular method (CIE 117/190), 0.25 H spacing, corrected to the luminaire's flux. Checked against DIALux evo with one round downlight: DIALux gives 19 in three rooms, LightCalcs 18.6 to 19.2. Not checked against DIALux: long luminaires, where the two directions differ.
- A room is given UGR by its bounding rectangle, one luminaire type at a time (the highest counts). Rounded to a whole number, this value decides the room's verdict, as in DIALux (`Report/TabularGlare.cs`, decided 2026-12-22); UGR at the grid points is shown for information. A room without a luminaire of its own, or with one that cannot be rated (on a wall, not above the eyes, no luminous opening in its file), gets no UGR verdict.
- **Energy**: rooms with settings on the Energy page show the EN 15193-1 result (see *Lighting energy*). Other rooms show installed power × the hours typed in the report window, when there are any.
- A luminaire's picture is shown when a PNG or JPEG with the photometric file's name lies beside it.
- **3D views** (`ReportOptions.IncludeScenes`, on by default): two pictures per room, the look and the illuminance in colours. See *3D view* below.
- **Light scenes** (`ReportOptions.IncludeLightScenes`, on by default): the levels, results and a plan of each scene, where an area has scenes.
- **Pages**: a room starts a page, or follows on a page that is at most a third full (`HeadingBlock.FollowsBelow`), and its parts follow each other; a chapter goes on under the one before when all of it fits there (`HeadingBlock.StaysIfItFits`). The painter puts two narrow plans side by side, does not split short tables and keeps the small print with its table. The index of the calculation objects is on the layout plan. The contents leave out the rooms' parts when they would need a second page. The harness checks that no page is nearly empty.
- **Data of light files**: "Null", "n/a" and the like count as not given, and a colour code in place of the colour temperature is read as one (840: 4000 K, colour rendering 80 or more).
- Not there: background areas of task areas, daylight.

### 3D view

The plan pane has a *Plan / 3D* switch (`UI/SceneViewerControl`): the rooms with the calculated light on every surface, as they look or in false colours; turn, move, zoom, stand on a floor, read the lux under the cursor, add the view to the report's pictures.

- `Compute/SurfaceSceneBuilder.cs` calculates the light on floors, walls and ceilings from a job's saved input when a view is first asked for, with the same emitters, screens and radiosity as the engines. Job files and results do not change, and old jobs work. It stays an illustration: verdicts use the engine's grid.
- The window's view is drawn by the graphics card with Direct3D 11 (`UI/Direct3DView.cs`, library SharpDX, as in Revit.IfcViewer): `Visualization/SceneGeometry.cs` turns the scene into triangles once, and only the camera changes while one moves. WPF's own 3D is no use here: Revit sets `RenderOptions.ProcessRenderMode` to software for the whole process, and then the processor draws it (13 frames per second for a furnished restaurant; `RenderCapability.Tier` still says 2). The price is a window of its own that no WPF element can lie over, so the tools are above it and the reading below. Each corner has a place in a row of colours, so the colours follow the value between the points; in false colours it has the value itself, and the card finds the colour for each pixel, so the steps have sharp edges. Frames per second, triangles and the card's name go to the log after a movement of more than a second.
- `Visualization/SceneRenderer.cs` draws the same on the processor for the report, saved pictures and the harness. The colours of both come from `SceneShader`, and the harness compares the two. A surface is drawn only from its lit side, so a room is open to a view from outside.
- Furniture, doors, windows, free-standing columns and the luminaires' bodies come from the model in Revit when the view is opened (*Furniture* button, on by default; off and on reads them again). `ModelGeometryReader` reads only what is at the rooms, `SceneFurnisher` puts it into the scene, cuts the walls open at doors and windows, and gives the things light from places every 0.5 m, on six sides. They are only seen: they throw no shadow, reflect nothing and change no value, and a point behind them says so instead of a value. In false colours they are grey.
- Models put together from linked IFC files have the same building several times: as walls, as generic models, as parts, and once more in the structural model, with the rooms and the wall openings as bodies. Shown, they would lie in the calculated surfaces in patches. So the reader leaves IFC rooms out, `PhotoModel.RemoveDuplicates` keeps one of the elements with the same box and area (the rule of Revit.IfcViewer), and `SceneFurnisher.HowToShow` leaves out what lies at a calculated surface and goes on behind it, unless its category says that it is furniture or equipment. The rest is shown as a whole, or cut straight at the room when it goes on to other rooms (ducts). A glass wall in an IFC opening is shown in it and the calculated wall is open there (`SceneFurnisher.Fill`). What still lies in exactly one place has a fixed order (`SceneRenderer.Nearer`). The log line "Read from the model" has the counts.
- The mouse works as in Revit's 3D view (Raul's wish): the wheel goes to the cursor, the wheel held down moves, with Shift it turns, with Ctrl it zooms, a double-click with it, ZF, ZE or ZA show everything. Revit turns about what is selected; nothing can be selected here, so the view turns about the point clicked last, else its middle. Standing in a room, turning is looking around and the wheel walks. The math is in `Visualization/SceneCamera.cs`.
- The look is indicative: surfaces are grey by their reflectance with a slight tint, brightness is set per picture. False colours are DIALux evo's fixed scale, in steps or seamless, of illuminance or (with reflections) luminance. With them the calculation surface lies in the room with its isolines and the room's name (`Visualization/ScenePlane.cs`, from the same `PlanPicture` as the plan).
- The view stays where it is when one changes between the area's lightings, calculates again or picks a light scene; another area starts with everything in view.
- Only the luminaires that give light in the shown calculation are lit. All others in the model are grey and see-through: those of the other lighting, of types not ticked, in linked models, and those dimmed to nothing in a light scene. A second one at the place of a calculated one, as an architect's model often has, is not shown.
- Not there: material pictures (such a material shows its shading colour), shadows of furniture, window views, mirror-like surfaces. The photorealistic picture has them. The 3D pages of the report are made without Revit, so they have no furniture; a view added with the button does.

### Photorealistic picture

The camera button of the 3D view makes a picture of the shown view, from inside a room or from outside, with the building, furniture and materials in Revit and the calculation's light. It is made by [Cycles](https://projects.blender.org/blender/cycles) (Apache 2.0), a program of its own that runs in the background; Blender is not needed.

- `Revit/ModelGeometryReader.cs` makes a 3D view cut to the room, the rooms open to it over room separation lines, and 4 m around them, exports it with its links and takes the view back. `Rendering/` is Revit-free: `PhotoModel` (what was read), `PhotoMaterials` (appearance to shader), `CyclesScene` (the scene file), `CyclesRunner` (the process), `PhotoPicture` (reads the EXR, sets the brightness, AgX curve).
- What is seen is what the 3D view shows, by the same rules (`SceneFurnisher.ForPicture`): the same furniture, doors, windows and luminaires, and the calculated floors, walls and ceilings with the model's materials laid on them. The model's own walls and slabs are not drawn there, because linked models have them several times and they would clash. What lies in one place has a fixed order here too: each part is moved towards the camera by a few hundredths of a millimetre to 2 mm, which leaves its place in the picture. Behind windows and open doors the model is as it is.
- From outside the camera looks through the nearest walls and the ceiling, as in the 3D view; they still keep the light in. Around the rooms is the window's background.
- Luminaires that give no light in the calculation are matt grey.
- Light: each luminaire is a flat emitter in the size of its luminous opening, radiance = intensity x maintenance factor / (area x cos), from the same `Emitter` as the engines. Cycles' IES node gives 0.0706650768 per candela and counts C clockwise from -Y, so its vector is turned. The light starts below the luminaire's body and below a ceiling that hides it; the body is seen but casts no shadow.
- Materials: Generic, Prism (opaque, metal, layered, transparent) and Glazing with colour, roughness, bump and picture textures. Procedural textures cannot be read from Revit: such a material shows its colour. A wall, floor or ceiling without a look of its own gets the area's reflectance. Where the model has no floor, ceiling or wall at the calculated one, that is plain, and the picture's note says so.
- The materials reflect as in Revit, not with the area's reflectances, so the light in the picture differs from the values. Verdicts never come from it.
- Program folder: `cycles` beside the plugin DLL or in `%LocalAppData%\RK Tools\LightCalcs\`. It is built from the v5.3.0 tag with Visual Studio 2022, `WITH_CYCLES_DEVICE_CUDA` and one kernel file per card family, without OSL, USD, Hydra, Alembic, OpenVDB and the window; it is not in this repository. Kernels: `sm_86` (RTX 30 series and RTX A2000; tried on an RTX 3080 only), `sm_89` (RTX 40 series and RTX 4000 Ada) and `sm_120` (RTX 50 series), the last two built and checked as files but not run on such a card yet. Every NVIDIA card needs driver 580 or newer. A picture takes about 1.7 GB of video memory (measured on the RTX 3080, large textures not measured). Without a card that works the processor does it, more slowly.
- "Graphics card test" at the foot of the sidebar (`Rendering/CardTest.cs`, `UI/CardTestWindow.xaml`): reads the card, driver and memory, makes a small test room's picture on the card and on the processor and compares them, then a full-size one on the card, and saves the log as `LightCalcs_CardTest_<time>.txt` in Documents, without the names of the user and the computer. The room's light is made up and no result comes from it.
- **Saved by itself**: before a project's first picture the user is asked for a folder (`LightCalcsProject.PhotoFolder`), later pictures go there without a question; it is asked again when the folder is gone. `IO/PhotoStore.cs` names the files after area, scene, room, lighting and time and never overwrites or deletes one. What each picture shows is kept in `LightCalcsProject.Photos`. The latest are listed (`UI/PhotoGallery`) under a button of the 3D view and in the report window, where a tick puts one on the picture pages or the cover.
- **Settings** (Settings window, `Rendering/PhotoSettings.cs`): resolution, shape, quality, brightness, file type, card or processor. They are kept in `ui.json` of this computer, for every project. A picture too large for the card's memory is made on the processor, and the next one tries the card again.
- Check: `--cycles <cycles.exe>` in the harness compares the picture's light with the calculation pixel by pixel in bare rooms, and makes pictures of the furnished room to be looked at beside the 3D view's (TESTING.md).
- Tried in Revit 2026 on the test model and on a furnished flat of Autodesk's Snowdon sample (kitchen, doors, windows, links): 21 to 32 s on an RTX 3080, both models unchanged afterwards.
- A pendant shines from the lower edge of its body, in the picture and in the calculation.
- Open: a trial on RTX 50 series, RTX 4000 Ada and RTX A2000, AMD and Intel cards, OptiX, the licence texts of the libraries beside Cycles, an installer for the folder, daylight.

## To DIALux and back

The DIALux window (`UI/DialuxWindow`) saves the shown area as an STF file, which every DIALux evo opens, and reads the project DIALux saved. IFC import is only in DIALux evo Pro, and DIALux exports no STF.

- **To DIALux** (`Dialux/StfWriter.cs`): the ticked rooms with their heights, reflectances and working plane, every luminaire that lies in one of them (linked ones too) at the place of its light, columns, shafts and, when ticked, furniture as boxes. The light files are copied to a folder beside the STF file. DIALux makes a stand-in for each type, "STF placeholder 1", "2"…, which the user replaces with the real luminaire; free DIALux takes light files only from its member makers, and the plugin does not go round that.
- **What was sent is kept** (`DialuxExport`, the last five of each area), because an STF file has no ids. The project DIALux saves is compared with it.
- **From DIALux** (`Dialux/EvoProject.cs`, `DialuxComparison.cs`): an .evo file is a ZIP with the project as STEP text and an XML that names each object's members. Members are read by name, so a later version works as long as the names stay; the window says so when the version is not 13.2, the one that was checked. LightCalcs only reads .evo files, it never writes one. Results in the project are not read.
- A luminaire is known by the id DIALux gave it once it was compared, before that by its place (1 cm), and else by its order in the project, which DIALux keeps.
- **Into Revit** (`Revit/LuminairePlacer.Dialux.cs`): the ticked changes in one transaction, one Undo. The light is moved and turned by what it moved in DIALux, not to an absolute place, so a wrong height of the family's light does not add up. One that Revit does not allow is left as it was, with the reason in the list. Luminaires in linked models and changed walls are only listed.
- Doors and windows do not come over in any form of STF that was tried (evo 13.2). DIAL sends the STF description on request.
- A real product's light is not as deep in its body as the stand-in's: up to 5 cm of height is taken as the product, not as a move, so the luminaire stays on its ceiling in Revit (`DialuxComparison.HeightDifference`).
- Sending reads the luminaires from Revit first. The five states before changes were made are kept (`DialuxExport.Before`), so after an Undo in Revit the same project gives the same changes again.
- Tried in Revit 2026 with DIALux evo 13.2 on the test model, one room with four luminaires: moved, turned, removed, copied and replaced ones came back to the right places, and one Undo took them back.
- Not tried yet: several rooms, linked models and columns from Revit, tilted luminaires, several storeys, the C0 direction of IES files, furniture boxes, projects of DIALux evo 14, Revit 2024.
