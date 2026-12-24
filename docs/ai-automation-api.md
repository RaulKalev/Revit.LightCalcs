# Automation API

Drives LightCalcs without its window, for an AI agent through the revit_mcp connector (repo `RaulKalev/EULE_MCP`, tools
`revit_lightcalcs_*`). The code is in `Automation/`: `LightCalcsAutomation` talks to Revit; the rest is Revit-free and unit
tested: `AutomationProtocol` (requests and answers), `AutomationRunRequest` (a run's settings and its area),
`AutomationJob` (the running calculation), `AutomationResults` (values and verdicts), `AutomationLightFile` (a type's light file) and
`AutomationTrialRequest` / `AutomationTrial` (layouts that are not in the model), `AutomationReportRequest` / `AutomationReport` (the PDF),
`AutomationDrawing` (results in a plan view) `AutomationZones` (escape routes, open areas and high-risk task areas) and `AutomationTaskAreas` (task areas and room types).

## Calling it

```csharp
namespace LightCalcs.Automation;
public static class LightCalcsAutomation
{
    public static readonly int ApiVersion;                          // 14
    public static string Run(UIApplication app, string requestJson);
}
```

The connector is another add-in, so it finds the class by name with reflection, and only Revit's `UIApplication` and JSON
text cross. **The namespace, class, field and method names are a contract.** So are the operation and field names below:
add new ones and raise `ApiVersion`, never rename or remove.

- Call it on the Revit API thread. It works on the active document and never throws.
- After a rebuild, AppLoader leaves the old build loaded beside the new one. The caller must choose the newest.

Every answer has `ok`, `status` (`done`, `refused` = the request must change, `failed` = an error), `message` and
`apiVersion`, then the operation's own fields.

## Operations

Only `draw` changes the model. `run` and `setZones` change the project's LightCalcs areas, `job` can cancel and save and `setLightFile` changes the
light file of a type; `report` writes a file; the others only read. Version 2 added `run`, `job` and `getResults`, and `lastJob` in `status`;
version 3 added `setLightFile`; version 4 added `tryLayout`, trials in `job` and `lastJob`, and light files for types that are loaded but not placed;
version 5 added `report` and `draw`, and reports in `job` and `lastJob`; version 6 added `setZones`, and `zones` in `run`;
version 7 added `listProfiles`, and room types, task areas and cylindrical, wall and ceiling values in `run`, `tryLayout`, `getResults` and `draw`;
version 8 added `luminaireLinks` in `listRooms`, `listLuminaires`, `run` and `tryLayout`, and `linkedLuminaires` and `linkedElementIds` in the answers;
version 9 added the zone kind `HighRiskTaskArea` with `heightM` and `taskLx`;
version 10 added the mode `Exterior` (outdoor lighting, EN 12464-2) for areas set up in the window: `run` with `area` calculates one again, and
`getResults`, `draw` (quantity `OutdoorGlare`) and `report` take it;
version 11 takes several light parts in `path` of `setLightFile`, and turns the light of a long luminaire along its family when `turnDeg` is missing;
version 12 reads the safety equipment of the families marked in the window again in `run` of an emergency area, and tells in `zones` with `fromModel` which equipment that is;
version 13 added calculation surfaces (`kind` `Surface` in `taskAreas`, `General` in `zones`) and the results of stairs, which are picked in the window;
version 14 added the background area of task areas (`backgroundAverageLx` and the fields beside it) in `getResults`.

A type without a light file chosen in LightCalcs uses the one its shared parameters name in the model (`LightCalcs_Valgusfail`), when it is on this
computer. `setLightFile` does not write these parameters; the window's *Save on types* does.

### `status`

`document`, `version`, `operations`, `windowOpen`, and `areas`: `id`, `name`, `rooms`, `luminaires` and `lightings`
(`mode` Emergency or Normal, `results` NotCalculated, Current or Outdated, `lastRunUtc`, `maintenanceFactor` or null when
the user entered none). `lastJob`, when one was started this way in this Revit session, is what `job` returns.

### `listRooms`

| Field | |
|---|---|
| `level` | A level's whole name, or a part only one level has; `*` = every level. Missing: the active floor plan's. When the active view is no plan the request is refused with `levels` to choose from. |
| `find` | Only rooms with this text in number or name. |
| `luminaireLinks` | Names of the linked models (their file's title; "(2)" after the second instance of one) whose luminaires count too. Missing or `[]`: only the open model's. An unknown or unloaded one is refused, with `links`. |
| `category` | The luminaires' category, such as `OST_LightingFixtures`. Missing: the active area's, else the user's last. |

Returns `level`, `luminaireCategory`, `notEnclosed` (rooms left out because their walls do not close), `unloadedLinks` and
`rooms`: `key`, `number`, `name`, `level`, `areaM2`, `link` (when it is in one) and `luminaires` (the count; null when the
room has no usable outline). Rooms and luminaires are found by the same code as in the window: links and phases as in
*Read rooms*, luminaires from the open model and the links named in `luminaireLinks`. `linkedLuminaires` counts, by link name, those of the
other links in a room; it is missing when there are none.

### `listLuminaires`

| Field | |
|---|---|
| `rooms` | A list of keys, numbers, "number name" or names. Missing: every room of the level. A name that fits no room or several is refused, with `candidates`. |
| `level` | As above; with `rooms` and no level, every level is searched. |
| `category` | As above. |
| `luminaireLinks` | As above. |
| `includeElementIds` | Adds `elementIds` to each type, and for linked luminaires `linkedElementIds` (`linkUniqueId`, `elementId`): their ids are other elements in the open model. |

Returns `types`: `type` ("Family : Type"), `count`, `mounting` and `lightFile` (null when none is chosen; else `path`,
`usable`, `problem` or `format` and `fluxLm`, and `turnDeg`); `typesWithoutUsableLightFile`; and `rooms` with the count of
each type in them. A luminaire on the edge two rooms share is counted in both rooms but once in `types`.

### `run`

Starts a calculation and answers at once; follow it with `job`. The model is read as it is now, the job is built and
calculated by the window's code, and the area is saved, so the window shows it as its own.

| Field | |
|---|---|
| `rooms` | Rooms as in `listLuminaires`: a new area is made of them (`level`, `category` as above; `areaName`, else the rooms' names). Existing areas stay as they are. |
| `area` | Instead of `rooms`: an area's id or name. Its rooms and luminaires are read again, and what the request does not give stays as the area has it. An area drawn from lines keeps its outline and its picked luminaires. |
| `mode` | `Emergency` or `Normal`. Required for a new area and for one with both lightings. The area then shows this lighting. |
| `gridSpacingM`, `heightM` | Point spacing 0.1-10 and height above the floor 0-10. Required the first time a lighting is calculated. |
| `borderM` | Strip along the walls without points, 0-10. |
| `maintenanceFactor` | 0.01-1. Required unless the area has one or `withoutVerdict` is set. |
| `ceilingReflectance`, `wallReflectance`, `floorReflectance` | 0-0.95, Normal only. |
| `ceilingHeightM`, `eyeHeightM` | 1-50 and 0.5-3, Normal only. Without a ceiling height each room's highest ceiling luminaire gives it. |
| `requiredAverageLx`, `requiredUniformity`, `highestUgr`, `utilisationProfile` | Normal only. At least one value is required unless the area has one or `withoutVerdict` is set. |
| `requiredCylindricalLx`, `requiredWallLx`, `requiredCeilingLx` | Normal only. Averages of the cylindrical illuminance at eye height, of all walls together and of the ceiling. |
| `profile` | Normal only. A room type of `listProfiles`, such as `34.2`: its values are taken, and a value given beside it wins. The user chooses the room type; never pick it for them. |
| `taskAreas` | Normal only. The area's task areas from now on, at most 200 of `{"name": "Desk 1", "points": [{"x": 1, "y": 2}, …], "heightM": 0.75, "requiredAverageLx": 500, "requiredUniformity": 0.6}`; `[]` takes them all away, missing keeps them. `points` go around it, in m, in the model's internal coordinates. What a task area does not say is as for the room. In a room with task areas the average and the uniformity are judged on them, the 0.5 m around them and the background area. With `"kind": "Surface"` it is a calculation surface instead: only the light on it, judged by nothing but the values given for it, and the room is judged as without it. Stairs picked in the window stay whatever is given. |
| `luminaireLinks` | The linked models whose luminaires in the rooms take part from now on. Missing: an area keeps its choice, a new one takes the open model's only, and `notes` tells what the links hold. The user chooses: the same luminaire is often in both models and would light twice. Refused for an area drawn from lines. |
| `leaveOutTypes` | Luminaire types that take no part. Missing: an area keeps its choice, a new one uses every type. An area calculated for its other lighting for the first time starts with the types the first one leaves out, when it leaves some out; `types` and `notes` tell. |
| `withoutVerdict` | The user agreed to values without a pass or fail. |
| `zones` | Emergency only: escape routes, open areas and high-risk task areas to add or change, as in `setZones`. |

Refused, with nothing saved: an open window, a job still running, an unknown field, a value out of the window's range, a
room that is gone, and whatever would stop the run in the window. What only the user can decide comes back in one answer:
`missing` (`field`, `why`), `typesWithoutUsableLightFile` and `types`.

Returns the job as `job` does, and `newArea`, `settings` (all that is used, with `notGiven`: those that come from the area
or from the window's starting values, to be shown to the user), `types` with `leftOut`, and `notes` (the Run page's warnings
and what else the user should know).

### `job`

`jobId` (missing: the last one started) and `cancel`. Returns `jobId`, `state` (`running`, `canceling`, `completed`,
`canceled`, `failed`), `areaId`, `areaName`, `mode`, `luminaires`, `points`, `startedUtc`; while it runs `progressPercent`
and `elapsedSeconds`, afterwards `calculationSeconds`, `warnings`, `error` and `savedInArea` with `notSavedReason`. While the
window is open the results wait: it would write its own copy of the area over them. The next `job` or `run` after it closes saves
them. A job of an earlier session is found by its files when it completed.

### `getResults`

`jobId`, or `area` with `mode` when both lightings have results. Returns `results` (`Current` or `Outdated`), `calculatedUtc`,
`calculatedWith`, `warnings`, `savedInArea` and:

- `rooms`: `room`, `key`, `areaM2`, `luminaires`, `points`, `averageLx`, `minimumLx`, `maximumLx`, `uniformity`; for normal
  lighting also `ugr` (tabular method, the judged one), `ugrAtPointsUpTo`, `verdict` (`Pass`, `Fail`, `NotAssessed`), `reason`
  and `checks` (`name`, `required`, `value`, `passed`), with the area's `required` values beside them. Also `cylindricalLx`, `wallLx`, `ceilingLx`
  (averages; null in results of an older version) and, in a room that has some, `taskAreas` (`name`, `kind`: `Task`, `Surface` or `Stairs`, `heightM`: null for stairs, `points`, `averageLx`, `lowestLx`, `uniformity`,
  `surroundingAverageLx`, `surroundingUniformity`, `backgroundAverageLx`, `backgroundUniformity` (the floor up to 3 m farther out; null outdoors, where the room ends before it, and in results of an older version, which are then `NotAssessed` until calculated again), what is required of them, `pointsAboveTheCeiling` of a stair that were left out, `verdict`);
- outdoor lighting (`Exterior`): the rooms have `rgUpTo` (glare rating, text), `verdict`, `reason`, `checks` and `taskAreas`; beside them stand `upwardSharePercent`,
  `required` (`averageLx`, `uniformity`, `highestRg`, `environmentalZone`) and `notChecked`, what LightCalcs does not judge. Tell the user that too.
- `zones` (emergency lighting): `zone`, `kind`, `points`, the lx values, `verdict`, `reason` and `checks` with their `clause` of EN 1838. `General` is a calculation surface: values at its `heightM`, never a verdict. `Stairs` are judged as an escape route on their treads.

Values are rounded as in the window and the report: a lowest value and a uniformity are cut off, so none reads as reaching a
limit it misses. Outdated results are not judged. `Current` compares with the area's stored inputs, not with the model:
calculate the area again to take in model changes.

### `listProfiles`

No fields. Returns `edition` and `profiles`: `profile` (the row of the standard's tables), `name`, `nameEt` and the required values under the
names of `run`. They are the standard's basic values, checked against it (docs/roadmap.md, section 8). The
message names the rows that count on the floor, such as corridors and stairs: their calculation height should be 0.

### `setLightFile`

Gives a luminaire type the file the user named, as choosing it on the Luminaires page does: it then holds in every area of
the project, also for areas made later. Other projects do not get it: the same family type is another product there.

| Field | |
|---|---|
| `type` | "Family : Type" of a luminaire type loaded in the model, placed or not. Another one is refused, with `types`. |
| `path` | Full path of the IES or LDT file on this computer. The file is read first: one that cannot be used is refused with the reason. A luminaire with several light parts takes the file of each, with a vertical bar (U+007C) between them; the same file twice means two equal parts. |
| `turnDeg` | 0, 90, 180 or 270: turn of the light about the luminaire's axis. Missing: the type keeps the turn it has, or gets the one that lays a long luminaire of the file along a long family. |
| `category` | As above. |

Refused, with nothing saved, while the window is open or a job runs. Returns `type` (as in `listLuminaires`, `count` in the
whole model), `fileSays` (the names and numbers in the file, to compare with the luminaire in the model), `replacedPath` (the
file it had, or null), `changedAreas`, `areasToCalculateAgain` (those whose results are now outdated) and `notes` (the file's
warnings, a direction to check, and that the type counts as ceiling-mounted). The mounting is changed in the window.

### `setZones`

Adds escape routes, open areas and high-risk task areas to an area, changes or removes them, or, with neither `zones` nor `remove`, only gives those it has.
Both of the area's lightings share them; emergency lighting is judged on them by EN 1838. Calculate the area afterwards. To calculate
rooms with their zones in one step, give `zones` to `run`.

| Field | |
|---|---|
| `area` | The area, by id or name. |
| `zones` | A list of zones, at most 200, each with the fields below. |
| `remove` | Names of zones to take away. |

| Zone field | |
|---|---|
| `name` | A zone of this name in the area is changed and keeps what is not given; another name adds a zone. Missing: the room's name, else "Escape route 1" and so on. |
| `kind` | `EscapeRoute`, `OpenArea`, `HighRiskTaskArea` or `General`, a calculation surface that only shows its light. Required for a new zone. Stairs, places and equipment are added in the window; they can be read and removed here. |
| `room` | An open area that covers one of the area's rooms (key, number, "number name" or name) and follows it. A room is one open area: a second one under another name is refused. |
| `points` | Instead: `[{"x": 1.5, "y": 2}]`, along the middle of a route (2 or more) or around an open or high-risk area (3 or more). In m, in the model's internal coordinates, as `rooms` gives the outlines. |
| `lineIds` | Instead: element ids of detail or model lines along the middle of a route, joined end to end, or closed around an open or high-risk area. The shape is copied, so the lines can go afterwards. |
| `widthM` | The route's width, 0.1-100. Required for a route, never assumed: how much of it is judged depends on it. |
| `heightM` | Height of a high-risk task area's working surface above the floor, 0-10. Required for one, never assumed. Also the height of a calculation surface (`General`), where missing means the floor. |
| `taskLx` | The average illuminance the task of a high-risk area needs in normal lighting (EN 12464-1), 1-100000. Required for one, never assumed: the limit of EN 1838 is 10 % of it, at least 15 lx. |

Refused, with nothing saved: an open window or a running job, a shape that is wholly outside the area's rooms or too small for a calculation
point, and a width, height or `taskLx` that is not known (`missing`). Reading works with the window open.

Returns `zones` (`name`, `kind`, `source`, `points`, `widthM`, `lengthM` and `judgedWidthM` or `areaM2`, `heightM`, `fromModel` (equipment: read from a family the user marked in the window), `taskLx`, `calculationPoints`, `outsideTheRooms`: how many
of these lie outside), `rooms` with their `outline`, `added`, `changed`, `removed`, `emergencyResults`, `areasToCalculateAgain` and `notes`.

### `tryLayout`

Calculates ways to place a luminaire type in one room without placing anything, with the job building, engine and judging of
`run`. It writes nothing: no area, no job file, no element. Follow it with `job`, which gives the values. To keep results, place the
chosen layout and `run` the room.

| Field | |
|---|---|
| `room` | One room, named as in `listLuminaires`; `level` and `category` as above. |
| `type` | "Family : Type" loaded in the model, with a light file. Another one is refused, with `types`. |
| `mountingHeightM` | Height of the insertion points above the room's floor, 0.5-50. |
| `layouts` | 1 to 12 of `{"columns": 3, "rows": 2}` or `{"points": [{"x": 1.5, "y": 2}]}` (m, the model's internal coordinates). Columns run along the room's longest wall, rows across it, evenly, half a step from the walls; places outside the room are left out. At most 500 luminaires each. |
| `rotationDeg` | Turn of every luminaire in plan, counter-clockwise from the way the family is drawn. Missing: 0. |
| `keepTypes` | Types already in the room that stay and give light; `[]` = none. Required when the room has luminaires. |
| settings | As in `run`, always for `Normal` lighting (`mode` may be missing): `gridSpacingM`, `heightM`, `borderM`, `maintenanceFactor`, reflectances, ceiling and eye height, required values, `withoutVerdict`. |

What only the user can decide comes back as in `run`, with `loadedTypes` when the type is missing. Refused while a job or another
trial runs; the window may be open. A pendant's light is taken as far below the insertion point as that of the luminaires of its
type in the model; when there is none, `notes` says so.

Returns what `job` returns for a trial (`jobId`, `state`, `trial` true, `room`, `layoutCount`, `calculated`, times), and `settings`,
`type`, `keptLuminaires` and `notes`. When it has ended, `job` adds `layouts`: `layout` (its number), `columns`, `rows`, `columnStepM`,
`rowStepM`, `columnDirectionDeg`, `outsideTheRoom`, `newLuminaires`, the fields of a room in `getResults`, `warnings`, or `error`.
A layout that did not fail, or the only one, also has `place`: `on` (`level`, `ceilingFace` or `other`), `typeId`, `placementType`,
`levelName` and `placements` in mm with `rotationDegrees`. On a `level`, `z` is the height above it; for a `ceilingFace` it is 100 mm
below the mounting height and the face must be within `maxDistanceMm`, so a slab higher up is not taken for the ceiling, and the
turn is counted as seen from below. Values of a trial are lost when Revit closes; `getResults` does not have them.

### `report`

Writes the PDF report of the report dialog, by the same code, in the background; follow it with `job`. What the request does not say is as
in the dialog (contents, layout, criteria, project details, language), and the dialog's settings stay as they are.

| Field | |
|---|---|
| `areas` | Ids or names of the areas to report. Missing: those ticked in the dialog. Rooms unticked there stay out. |
| `mode` | `Emergency` or `Normal`, to report only that lighting of the `areas` given. Missing: both, as far as they are calculated. |
| `path` | Full path of a `.pdf`, or an existing folder. Missing: the folder the dialog offers (the last one used, else the model's). |
| `overwrite` | Replace the file named in `path`; without it an existing one is refused. A name chosen here gets a free number instead. |
| `language` | `English` or `Estonian`. |
| `csv` | Also write the room summary and the grid values as CSV beside the PDF. |

Refused while a job runs or another report is written. The window may be open: `windowOpen` then says that its latest changes may be missing.
Returns `jobId`, `state`, `report` true, `path`, `areas` (`name`, `mode`, `results`, `roomsLeftOut`), `areasLeftOut`, `language`, `layout`
and `emptyProjectFields` (project details that print as nothing). Outdated areas are in the report without verdicts, as in the dialog. When it has
ended, `job` gives `pages`, `csvFiles` or `error`.

### `draw`

Draws an area's results into a plan view as *Draw in Revit view* does (coloured squares, with the zones on top), or removes them.
It is the only operation that changes the model: ask with `preview` first.

| Field | |
|---|---|
| `area`, `mode` | The area, by id or name, and its lighting when both have results. |
| `view` | Id or name of a floor or ceiling plan. Missing: the active view. Refusals list `views`. |
| `quantity` | `Illuminance` (default) or `Ugr`. |
| `zonesOnly` | Only the zones with their verdicts (*Draw zones only*). |
| `remove` | Instead: remove everything LightCalcs drew in the view. When there is nothing, `views` lists where there is. |
| `preview` | Only tell what would be drawn or removed. |

What LightCalcs drew in the view before is replaced. Returns `view`, `viewId`, `level`, `results`, `quantity`, `points`, `regions`, `colours` (the
values of each colour, since no legend is drawn), `hiddenBelowLx` when the area hides low values, `zones` with verdicts, `replacedElements`,
`notes` (such as a plan of another level) and, once drawn, `elements`. Outdated results are drawn without verdicts. The filled region,
line and text types made for the drawing stay in the model after removing it, as with the window.

A missing light file, maintenance factor or required value is reported, never filled in: the caller must ask the user.
