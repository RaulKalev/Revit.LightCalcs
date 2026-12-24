# LightCalcs UI design

LightCalcs uses the same design language as the Sentinel plugin (`RaulKalev/Revit.Sentinel`, `docs/design/README.md`):
Apple-style clarity and hierarchy, built from native WPF so it behaves like a Windows window.

## Design system

- **Tokens** (`UI/Themes/Tokens.xaml`, identical to Sentinel): Segoe UI Variable. Type sizes: caption 11, secondary 12,
  body 13, emphasis 14, section 15, title 20. Controls are 32 DIP (28 compact), grid rows 36. Spacing 4/8/12/16/24.
  Radii: 4 small, 6 control, 10 card, 12 floating.
- **Palettes** (`DarkTheme.xaml`, `LightTheme.xaml`) hold semantic keys only (`Surface.*`, `Control.*`, `Text.*`,
  `Accent.*`, `Row.*`, `Status.*`, `Viewer.*`). Both define every key; the window and pages contain no colours.
- **ThemeManager** swaps the palette at runtime and follows Windows: high contrast (every key mapped to `SystemColors`),
  "Transparency effects" off (solid materials, no shadows), "Animation effects" off (fade only), and "Text size"
  (Accessibility): the sidebar, title, pages and status line scale with it, layout included. The dark/light
  choice, window placement, last page and page width are remembered in `%LocalAppData%\RK Tools\LightCalcs\ui.json`.
- **Motion**: press feedback is instant (fill + 0.97 scale on pointer-down); hover fades in over 100 ms and out over
  150 ms on its own layer, so the palette's hover colour is reached exactly. Pages slide 8 DIP in the direction of
  travel in the sidebar (down the list: up from below; up the list: down from above), fading only with reduced motion.
- **Styles** (`LightCalcsStyles.xaml`): Sentinel's buttons (primary / secondary / plain / destructive / icon),
  inputs, segmented control, sidebar items, lists, grid, menus, tooltips and scrollbars, plus LightCalcs additions:
  numeric fields with units, editable grid cells, a thin progress bar, settings rows and the floating viewer tools.

## Layout

- **Sidebar** in workflow order: *Set up* (Model, Luminaires, Zones, Grid) then *Calculation* (Layout, Run, Results, Scenes, Energy). Ctrl+1…9 switch
  pages. The Luminaires item counts the luminaire types; Run shows the progress while an analysis runs. Below 1240 px
  the sidebar is icon-only. DIALux sits at the bottom and opens `DialuxWindow` beside the main
  window (not over it: Revit works for it while it is open). Settings under it opens
  `SettingsWindow`, with the same frame: sections in a sidebar (general, shortcuts, 3D view shortcuts, graphics card, photorealistic pictures). The
  plugin's other windows get the main window's frame from `DialogFrame.Apply(this)` instead of the Windows title bar.
- **Title area** shows the page name and a one-line description, with the standard Windows caption buttons.
  The window uses WindowChrome, so Snap, Win+arrows, native resize borders and the DWM shadow work.
- **Body**: the page on the left, the live plan on the right in a rounded surface. The splitter between them shows
  an accent line on hover; its position is remembered.
- **Area bar** above the pages: a button that looks as a combo box and opens the project's areas, each with a glyph and a
  caption (calculated with date, *Changed since calculated*, *Not calculated*), and under each its Revit rooms by number
  (`Domain/AreaMenu.cs`). From six lines on there is a search field; the arrows, Enter and Esc work while typing. Choosing a
  room moves the plan and the 3D view to it, outlines it in the plan and leaves only its results and zones on the Results
  page; choosing the area shows everything again. It is a view only and is not stored: the settings on the pages, the run and the report are
  the whole area's. *Fit* in the plan and *Overview* in 3D show the whole area without leaving the room. Beside it are add
  and *⋯* with duplicate, rename (the button turns into a text field: Enter or leaving it renames, Esc cancels) and delete
  (Undo on the status line). The bar is disabled while a calculation runs.
- **Status line** under the content: the last result with a glyph, and the progress while running. After a
  destructive action it offers **Undo** (or *Draw again* after *Remove from view*) for 15 s or until the next
  message; Ctrl+Z does the same outside text fields. Destructive actions never ask first.

## Pages

- Each page has one primary (filled) button for its next step: *Read rooms*, *Pick luminaires*,
  *Continue to Run*, *Find the layout*, *Run calculation*, *Draw in Revit view*. Other actions are secondary; destructive ones (*Clear*,
  *Remove from view*) are red plain buttons set apart on the right.
- There is no Save button: every change is written to `settings.json` 0.6 s after it is made (and on close).
- Settings are grouped cards with the label (and a short hint) on the left and the value on the right. Numbers are
  right aligned with the unit after the field.
- **Validation is inline**: a value out of range or not a number turns the field red and replaces the hint under
  its label with what to enter (`FieldHint`). The typed value stays as typed, and the Run checklist blocks until it is fixed.
- The Luminaires table shows one row per family type with its count, level and mounting (*Ceiling* / *Wall*). The *Use* tick leaves a type out of the area's run and plan; its row stays. A light file or turn chosen here applies in every area, and the status line says in how many. The
  category list uses Revit's names (*Lighting Fixtures*, …).
- *Light files on the family types* on the Luminaires page is the only place that writes them on the types: the hint says how the list and the model compare, *Save on types* writes, *Use Revit's* shows only when a type has another file there. Once a project has the parameters, a new choice is written by itself and the status line says so.
- The luminaire library is a window of its own (`UI/LibraryWindow.xaml`): the linked folder on top, a list with search and manufacturer on
  the left, the data sheet of the chosen luminaire on the right (picture, polar curve, data). *Use this luminaire* or a double click gives
  the file to the type it was opened for; *Other file…* takes one outside the folder. *Find on the web…* and *Add files…* are under the folder; a card below them offers new downloads and says what was added. A file that cannot be used has a warning icon.
- The Model page lists the Rooms of the floor after *Read rooms*, with a tick for each room in the area, its size and, for a
  linked room, the model it is in. A tick acts at once and brings the room's luminaires (unticking takes them away; ones picked outside the rooms stay); the first one replaces a boundary made another way (Undo brings
  it back). The area's own rooms are always listed, also before the rooms are read again.
- The Zones page lists the area's escape routes and open areas with their width, size and EN 1838 verdict (*Pass*,
  *Fail*, *Not assessed*, *No result*; the numbers and clauses are in the tooltip and on the Results page). The
  maintenance factor above the table starts empty; without it nothing is judged. A verdict disappears when
  any input of the area changes (luminaires, walls, zones, the factor), until the next run. The plan outlines each zone's evaluated part in the verdict's colour and marks its lowest value. Dots show where a route goes dark if one luminaire fails, and a ring marks a luminaire over the glare limit. *Pick exits and turns* takes clicks in a floor plan until Esc; *Pick equipment* takes two (the equipment and a point in front of it), and its height is entered in the table, empty until then. Near a wall it always faces squarely away from it; the second click only chooses the side. Both are a square on the plan.
- *Equipment from model…* opens `UI/SafetyWindow.xaml`: the family types placed in the model and its linked Revit models, with search; the marked ones first, then those whose name sounds like safety equipment. Nothing is ticked beforehand. *Use these* gives every area of the project its pieces (Undo on the status line); they follow the model when the rooms or walls are refreshed.
- *Draw in Revit view* puts the zones on top of the heatmap, with a white edge under their lines; *Draw zones only* leaves the heatmap out. Labels give the name, the lowest value and the verdict in words, in the report's language. *Remove from view* deletes both. The lines drawn cannot be picked as walls or routes.
- The Layout page asks for a room, a luminaire type and a mounting height, says what is missing with a *Go to …* button, and lists the layouts found with their values and verdict. The plan shows the chosen one, labelled *Proposed layout, not in the model*, only while this page is open. Any change to what the layouts were calculated from clears the list. *Place in Revit* is the only step that changes the model; Undo on the status line removes the new luminaires. When old ones were replaced, Revit's own Undo brings them back.
- The Run page opens with **Before you run**. While the calculation engine is unavailable (the case in this version) it
  starts with a notice, *Calculation not available*, with the reason, and Run stays disabled. It then shows: the boundary and luminaires the run will use, and warnings when they
  do not belong together (luminaires outside the boundary, on another level, or picked in another project; boundary
  from another project) with a *Go to …* button. Blockers (no engine, no boundary, no luminaires, invalid fields) disable Run,
  and the reason is shown under the buttons. The sidebar's Run item counts the open items. The checks are
  `Domain/RunPreflight.cs` (unit tested).
- The Run and Grid pages have the same switch between emergency and normal lighting. Luminaires that are not in the shown
  calculation are not on the plan; in the 3D view, with the furniture on, they are grey and see-through in any light and in false colours, and grey in the photorealistic picture.
  Changing the lighting leaves the 3D view's camera where it is.
- Empty states say what to do: *No walls yet*, *No luminaires yet*, *No results yet* (with *Go to Run* and
  *Import latest*).
- The results summary shows each quantity's min – max or average, as its registry entry says (`QuantityRegistry`); with
  no results the page says *No results yet*. Synthetic test data (harness only) is always labelled *SYNTHETIC TEST DATA –
  NOT A LIGHTING RESULT* in the legend.
- The Model page ends with **Areas in the Revit model**: *Store in model* (secondary) writes a copy of every area and
  the report settings to a DataStorage element in one transaction; *Load from model* (plain) replaces the areas with
  that copy, with Undo. Results are not stored (they stay in each computer's job files).
- The Run page offers *Run all areas* (secondary) when the project has more than one area; the line under the
  buttons shows *Area 2 of 5* while it runs. While the calculation engine is unavailable it is disabled (as is the
  report dialog's *Calculate*), with the engine's reason as its tooltip.
- **Report dialog** (Results → *Create report…*, a window of its own with the same palette and styles): areas and
  their rooms on the left as a checklist (an area's glyph and caption say whether its results are current; areas
  without results cannot be ticked; each room shows its area, mean value and pass/fail in the status colours), with
  *Calculate N areas* for the ones that are not current. The middle column holds grouped cards: project details
  (cover and header fields, logo, description), contents (one checkbox per section), quantities (a small grid: each registered quantity
  against *Tables, CSV* / *Plans* / *Value charts*), criteria (minimum, room average and max : min, each with its checkbox and value; share of points; rooms without luminaires; no values are filled in by default) and page (language,
  paper as segmented controls). The right column is the preview: the pages exactly as the PDF prints them, on the
  viewer canvas colour with a soft page shadow, *Updating…* while it rebuilds (half a second after the last edit),
  page arrows, Page Up/Down and the wheel to page. The footer has *Also save CSV tables*, the result of the last save
  with *Open*, and *Close* / *Save PDF…* (primary). Everything chosen is stored with the project.
- **Report pages** (the PDF): white A4/A3 portrait pages, Segoe UI, a 10 pt accent band on the cover, section
  headings with a short accent rule, the project and section in the header, title, revision, date and page numbers
  in the footer, contents with links, tables with a light header band and hairlines, pass/fail cells in the status
  colours, plans in the plan viewer's false colours or on its pale paper, room outlines, walls, luminaires (blue,
  labelled L1…), isolines with labels that keep clear of room names and luminaires, a legend and a scale bar.
- **Results look as in DIALux evo**, so that who knows that program reads them at once. Only the
  background of the plan and the 3D view follows the appearance (`Viewer.CanvasBrush`); the calculation surfaces look as
  in DIALux in each. Walls are thin double lines, room names blue, luminaires outlines to scale: black and blue on light
  paper and on the surfaces, light grey and light blue on dark paper (`PlanSheet`). The report is always on white.
  - *Isolines* (the start), *False colours* and *Value chart* are three buttons; the one that is on shows the accent
    fill, and a click on it leaves the plan without results. The choice is remembered (`ui.json`).
  - Isolines are black with their values written along them, five for each room, on pale yellow. A value chart has a blue
    + at each point with its value, the lowest and highest ringed, and leaves points out when they would run together.
  - False colours are fixed: the same colour is the same illuminance in every room. Their scale is a bar along the
    bottom with two handles (1 and 3000 lx) that can be dragged to other colours, shared by the plan and the 3D view
    until the window closes. In 3D the bar also switches between lx and cd/m² and between seamless and stepped colours.
  - Not as in DIALux: isolines on the darkest colours are white, since black could not be read there.
  - UGR has no scale of its own in DIALux; it keeps green to red over its P2–P98 range.
- The plan's tools (Fit, Probe, the three pictures, Clear pins) are icon buttons on one floating bar, top left.
- **Plan viewer motion**: dragging tracks the pointer 1:1 at any display scaling (mouse DIPs are converted to the
  Skia surface's pixels) and a flick glides on and slows down; the wheel zoom settles smoothly around the cursor
  in steps proportional to the wheel delta (precision touchpads zoom finely); *Fit* and new content animate to
  the fitted view (0.32 s ease-out, zoom in log space). Any new input stops a motion where it is. With reduced
  motion the view jumps and does not glide. Hovering an aimable luminaire shows a halo and *Drag to rotate*; while
  dragging, the live angle.
- **Wall info**: clicking a wall line (within 6 DIP, a click rather than a drag; luminaires win) opens a floating card
  beside the point with the group's name, wall type, height, the clicked segment's length and
  thickness, and the group's segment count and total length. The group is drawn in the accent colour, the clicked
  segment stronger. The card follows the plan while it pans or zooms; Esc, its close button or a click on empty
  plan closes it.

## Verification

`scripts/selftest.sh` runs `scripts/xamlcheck.py` (XAML keys, styles, handlers, bindings, icon names) and the compile
check for net48 and net8.0-windows. In SoundCalcs the window was also rendered offscreen without Revit (every page,
dark and light) by a small WPF host with stand-in `RevitAPI` / `RevitAPIUI` assemblies; that host is not in this
repository, and the renamed, luminaire-based window has not been rendered or run inside Revit. The plan viewer's
pointer motion (glide, smooth zoom, animated fit) has not been exercised inside Revit either.

## Language

The window is in English or Estonian (Settings; the PDF report has its own choice). All code, messages and stored data stay
in English, and texts are translated only where they are shown, by `UI/Language/UiText.cs` from the table in
`UI/Language/EstonianTexts.cs` (English text → Estonian, `{0}` for what changes). A text without a translation shows in English.

- XAML: `Text="{t:T 'Read rooms'}"`. The markup compiler refuses an apostrophe inside it, so write `’`; `TExtension` turns
  it back. Bindings of messages: `Converter={StaticResource Tr}`.
- C#: messages stay plain English when a binding with `Tr` shows them; otherwise `UiText.T("…")`.
- After adding a text run `python3 scripts/textcheck.py`: it names every text without Estonian. `--wrap` puts `{t:T}`
  round new XAML texts.
- Changing the language closes the window and opens it again (`MainViewModel.ReopenWindow`); it is refused during a calculation.

## Keyboard shortcuts

`UI/Shortcuts/ShortcutMap.cs` holds every action, its default keys and the rules for allowed keys. The settings window, the
key handling and the tooltips all read it. To add an action, add it to the map and a case where the keys are handled; the ids
are stored in `ui.json`, so never rename one. A button that does what a shortcut does takes `ui:ShortcutTip.Action` (and
`ui:ShortcutTip.Text`) instead of `ToolTip`, which puts the current keys in brackets at the end. In the 3D view the mouse and ZF / ZE / ZA are fixed, as in Revit.
