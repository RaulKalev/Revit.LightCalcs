# Automation API

Drives LightCalcs without its window, for an AI agent through the revit_mcp connector (repo `RaulKalev/EULE_MCP`, tools
`revit_lightcalcs_*`). The code is in `Automation/`: `LightCalcsAutomation` talks to Revit, `AutomationProtocol` reads
requests and writes answers (Revit-free, unit tested).

## Calling it

```csharp
namespace LightCalcs.Automation;
public static class LightCalcsAutomation
{
    public static readonly int ApiVersion;                          // 1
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

All of them only read: neither the model nor LightCalcs' files change.

### `status`

`document`, `version`, `operations`, `windowOpen`, and `areas`: `id`, `name`, `rooms`, `luminaires` and `lightings`
(`mode` Emergency or Normal, `results` NotCalculated, Current or Outdated, `lastRunUtc`, `maintenanceFactor` or null when
the user entered none).

### `listRooms`

| Field | |
|---|---|
| `level` | A level's whole name, or a part only one level has; `*` = every level. Missing: the active floor plan's. When the active view is no plan the request is refused with `levels` to choose from. |
| `find` | Only rooms with this text in number or name. |
| `category` | The luminaires' category, such as `OST_LightingFixtures`. Missing: the active area's, else the user's last. |

Returns `level`, `luminaireCategory`, `notEnclosed` (rooms left out because their walls do not close), `unloadedLinks` and
`rooms`: `key`, `number`, `name`, `level`, `areaM2`, `link` (when it is in one) and `luminaires` (the count; null when the
room has no usable outline). Rooms and luminaires are found by the same code as in the window: links and phases as in
*Read rooms*, luminaires from the open model only.

### `listLuminaires`

| Field | |
|---|---|
| `rooms` | A list of keys, numbers or "number name". Missing: every room of the level. A name that fits no room or several is refused, with `candidates`. |
| `level` | As above; with `rooms` and no level, every level is searched. |
| `category` | As above. |
| `includeElementIds` | Adds `elementIds` to each type. |

Returns `types`: `type` ("Family : Type"), `count`, `mounting` and `lightFile` (null when none is chosen; else `path`,
`usable`, `problem` or `format` and `fluxLm`, and `turnDeg`); `typesWithoutUsableLightFile`; and `rooms` with the count of
each type in them. A luminaire on the edge two rooms share is counted in both rooms but once in `types`.

A missing light file, maintenance factor or required value is reported, never filled in: the caller must ask the user.
