# PLC I/O Planner — Requirements

**Status:** Agreed direction, v1 (supersedes `PLC_IO_Planner_Development_Brief.md`)
**Date:** 2026-12-17
**Reference example:** `Beckhoff_Components.drawio` (XM3.5 planning, done manually)

---

## 1. Problem

Planning the I/O and Beckhoff hardware for a machine is currently done by hand in draw.io, in these steps:

1. **Device tree.** List the machine's devices, grouped by area and function (e.g. UFF → Main Station → Feeding → AM8033 servo).
2. **Connections.** Break each device down into the signals and interfaces it needs (24V, 0V, DI, DO, analog, SSI, OCT, IO-Link, TwinSAFE, CANopen…).
3. **Counts.** Total each signal type, grouped by cabinet, with a list of the devices behind each total.
4. **Hardware.** Pick Beckhoff terminals and drives per cabinet.
5. **Channel assignment.** Decide which device signal goes on which channel (the "Card Channel Uses" page).
6. **E-bus order.** Order the terminals on each bus.

Any change in step 1 means redoing steps 3–5 by hand. The lists drift out of date ("below are not corrected yet") and mistakes creep in.

## 2. Goal

A Windows desktop app in which **the device tree, the connections, the selected hardware and the channel assignments are the only things the user enters**. Everything else is derived and always current: counts, groupings, used/free capacity, unassigned signals, the BOM and the I/O schedule.

The user picks the hardware. The app tracks it, checks compatibility, and shows what is left. Automatic hardware selection is **not** in scope for v1.

Users: the author at first, and possibly a few other engineers later. There is no server or database. Data is shared as files.

## 3. Technology and code structure

| Area | Choice |
| --- | --- |
| Language / runtime | C#, .NET 10 (LTS) |
| UI | WPF |
| Storage | YAML via `YamlDotNet` |
| Tests | xUnit project for non-UI logic |
| IDE | Visual Studio 2026 |

### Structure: MVC-style, not full MVVM

WPF has no built-in MVC. The structure used instead plays the same role and avoids a separate ViewModel layer:

- **Models** are plain C# classes, the same objects that get saved to YAML. Where the UI needs live updates, they raise change notifications (`INotifyPropertyChanged` / `ObservableCollection`; `CommunityToolkit.Mvvm`'s `ObservableObject` may be used just for this). **Views bind to models directly.**
- **Services ("controllers")** hold all the rules: compatibility, assignment, reconciliation, copy/copy-to, library import/export, validation, file I/O. They know nothing about WPF. This is the part that gets unit tests.
- **Views** are XAML plus **code-behind event handlers**. A handler reads the selection, calls a service and refreshes what is needed. Dialogs, drag-and-drop, context menus and TreeView selection live in code-behind.

Avoid DI containers, Prism, ReactiveUI, multi-project layering and per-view ViewModels.

```text
PlcIoPlanner.sln
├── PlcIoPlanner/
│   ├── Models/          # Project, Node, DeviceDef, HardwareDef, Connection, Channel, Assignment, SupplyBus...
│   ├── Services/        # ProjectService, LibraryService, AssignmentService, CompatibilityService,
│   │                    # CopyService, ValidationService, FileService, ReportService
│   ├── Views/           # MainWindow + dialogs (XAML + code-behind)
│   └── App.xaml
└── PlcIoPlanner.Tests/
```

## 4. Files

| File | Extension | Contents |
| --- | --- | --- |
| Project | `.ioproj.yaml` | One machine: tree, cabinets, buses, device and hardware instances, assignments, **embedded copies of the definitions it uses** |
| Library | `.iolib.yaml` | Reusable device and hardware definitions. There can be several (e.g. `beckhoff.iolib.yaml`, `field-devices.iolib.yaml`) |

Both are plain YAML and can be read in any text editor.

### The app folder is portable

Everything the app keeps for itself lives in a `Data` folder **next to the exe**, never in `%APPDATA%` or the registry. The whole application folder can be copied (e.g. on a flash drive) to a colleague and run from there, with the library and settings it contains.

```text
PlcIoPlanner\
  PlcIoPlanner.exe
  Library\sample.iolib.yaml      shipped with the build; seeds the local library on first run
  Data\
    library.iolib.yaml           the local library the app uses
    settings.yaml                remote library path, last project folder
    sync-base.iolib.yaml         the remote library as of the last sync (§5)
    Projects\                    default folder for the project Open/Save dialogs
```

- If `Data\library.iolib.yaml` is missing it is created from the sample library.
- Project dialogs open in the last folder used; the first time, in `Data\Projects`. Paths inside the app folder are stored relative to it, so they still work after the folder is copied.
- A missing or broken `settings.yaml` means default settings plus a warning, never a failure.
- If the `Data` folder can't be written to, the app says so at start-up and keeps running.

### Rules

- Every entity has a **stable ID**. Links always go through IDs, never through names, positions or paths. Renaming or moving something must never break a link.
- A `schemaVersion` sits at the top of every file, to allow later migrations.
- Output is laid out the same way every time (key order, indentation, list order) so that diffs in Git stay readable.
- `notes` fields are available for engineering comments. YAML `#` comments are **not** kept on save; this is documented for users.

### Robustness (no "blowing up")

Nobody is expected to edit the YAML by hand, but a bad file must never crash the app or lose data.

- **Load** validates everything: syntax, schema version, duplicate IDs, dangling references, unknown types/attributes, and channels claimed twice. All problems are listed with **file line numbers** where possible.
- If problems are found, the project opens **read-only**, with a problems panel. The user can then choose "Repair" (drop or unlink the bad items, with the list shown first) or close the project. Bad data is **never dropped silently**.
- An unreadable file is **never overwritten**.
- **Save** writes to a temporary file, keeps the previous version as `.bak`, then replaces the original.

## 5. Device library

The library is where reuse comes from: define the Panasonic GX-H8A-P once and place it many times.

- Holds **field device definitions** (sensors, motors, actuators, interlocks, pendants…) and **PLC hardware definitions** (EL/EK/EP terminals, AX8000 drives, EL72xx drives, couplers, power terminals…).
- Is edited in the app with the **library editor** (below). It only ever edits the *local* library; changes reach a shared library through sync.
- **Export:** the whole library, written to a `.iolib.yaml` (Library → Export library). Exporting selected definitions only may come later.
- **Import:** pick any `.iolib.yaml`; it is compared with the local library in the same review window as sync (below), and the user chooses per item what to copy in. The imported file is never changed. Identical items are skipped. *(A "keep both, renamed" choice for ID clashes is not built yet.)*
- **Placing** a definition in a project copies it into the project file. Later library edits do **not** change existing projects. Placing another item of a definition the project already has uses the project's copy (so all items in a project agree); if that copy differs from the library, the app says so.
- **Project definitions vs library** (Library → Update project from library…, or right-click a device → Update from library… for just its definition). One window lists every definition in the project that differs from the local library, devices and hardware:
  - Per row: kind, name, how many items use it, "differs from library" / "not in library", what updating would do ("no assignments affected", "2 assignment(s) freed", "1 assignment(s) become unverified"), and an **action**: *Update project from library* (default for differing rows), *Save project's version to library*, *Add to library* (only choice besides Skip for rows not in the library), or *Skip* (default for rows not in the library).
  - The selected row shows the differences field by field (project vs library, changed rows highlighted) and what happens to each assignment.
  - Apply asks for confirmation, listing every assignment that will be freed. The library file is written first; if that fails nothing is changed. Project changes have no undo. A summary follows.
  - **Update** replaces the project's copy and reconciles assignments as in §10: matched by connection/channel id; still compatible → kept; Unverified → kept (shows yellow); connection/channel removed or now Blocked → freed and listed (supply-bus links are re-checked against the bus voltage); a channel that changed from shared to exclusive keeps only its first assignment.
  - **Save to library** writes the project's copy into the local library (replacing the library's version, or adding it). Useful for definitions that came in with someone else's project file. The project is not changed.
  - The status bar says how many project definitions differ from the library.
- **Unused definitions:** when deleting a device, group or hardware part leaves a definition with no users in the project, the app asks whether to remove the project's copy too (one dialog listing all of them). If removed, placing it again later takes a fresh copy from the library.

### Shared ("remote") library and sync

A team can keep one shared library, e.g. on a network drive. Each copy of the app works from its **local** library and syncs with the shared one on request. Sync is **two-way** (pull and push) but **never automatic**: the app fetches, shows every difference, and the user decides.

- **Setting:** Library → Remote library settings: a file path. **Empty = offline**: only the local library is used and the status bar says so. If the chosen file doesn't exist but its folder does, the app offers to create it as a copy of the local library (how the shared library is set up the first time).
- **At start-up** (in the background, as a network path can be slow) the app compares the two:
  - path empty: offline, nothing checked;
  - path unreachable, file missing or file broken: a warning bar under the menu with the reason and **Fix path…** / **Retry** buttons; the app keeps working from the local library;
  - differences found: an information bar "*n* differences" with a **Review…** button;
  - no differences: the status bar says "in sync".
  It can be re-run any time (Library → Check remote library now).
- **Items are matched by kind + ID.** Projects are never touched by sync; they keep their own copies of definitions (see "Update from library").
- **Telling who changed what:** the app keeps `Data\sync-base.iolib.yaml`, the remote library as of the last time the two agreed. Comparing local and remote against it gives:

  | Situation | Shown as | Suggested action |
  | --- | --- | --- |
  | Added / changed on the remote only | blue | copy to local |
  | Added / changed locally only | green | copy to remote |
  | Deleted on one side only | blue / green | **Ignore**: deleting needs an explicit choice |
  | Changed on both sides | red, "conflict" | **Ignore** until the user picks a side or merges |
  | No base yet (first sync) | "only in local / only on remote / different" | only "add to local" is suggested; nothing is pushed by default |

- **Review window** (modelled on the TwinCAT XAE scan-compare dialog): one row per differing item with the local and remote versions side by side, colour-coded, and an **action per row**: *copy remote → local*, *copy local → remote*, *merge*, or *ignore*. Rows can be multi-selected and set together. Below the list, the selected item is broken down field by field (each connection/channel is one field) with differences highlighted. "Show identical items" shows the full lists.
- **Ignore** leaves the item as it is; it comes back the same way next time.
- **Merge:** for an item that exists on both sides. Field by field: a field changed on one side only is taken from that side automatically; a field changed on both sides (or with no earlier version to compare) must be chosen by the user. The merged result is written to **both** libraries.
- **Apply** asks for confirmation (and says how many items are deleted). Before writing, it **reads the remote again**: if anyone changed it since the comparison, nothing is written, the comparison is refreshed, decisions are kept for items that didn't change, and items that did change are marked "changed while reviewing" and reset to Ignore. A colleague's edit to the same item that this user is pushing then shows up as a conflict to merge.
- Writes go remote first, then local, then the sync base, each as a safe save with a `.bak`. If the remote write fails, nothing is changed.
- Known limit: two people pressing Apply in the same instant (a window of milliseconds between the re-read and the write) is not guarded against. Acceptable for a handful of users.

### Library editor

Library → Edit library opens a separate window on the local library, with its own **Save** (safe save with `.bak`; closing with unsaved edits asks). After a save the app reloads the library and re-checks the remote, so the "differences" notice offers to push the edits.

- **Left:** Devices / Hardware tabs; the list is grouped by category and filtered as you type. ✓ / ○ marks verified / not yet verified. **+ New** (asks manufacturer, part number, category), **Duplicate** (a full, unverified copy with a new id: the quick way to make a variant), **Delete** (projects keep their copy; sync offers the deletion as "Deleted in local").
- **Right, header:** manufacturer, part number, description, category, order code, datasheet (with **Browse…** / **Open**), verified (checkbox, by, date; "by" is left blank for the user), notes. The id is shown read-only.
- **Connectors grid:** name as marked, type (suggests types already used), notes.
- **Connections / channels grid:** name (devices) or label (hardware), type, the four attribute columns (**voltage, signal range, motor type, feedback**: enabled only where they apply to the type; dropdowns suggest common values, anything can be typed), current draw (Supply only), **supplied by** (power only), shared (hardware only), **connector**, **pins**, **wire**, other attributes as `key=value; …`, notes. ▲ ▼ reorder, Remove.
- **Hardware: Add channels…** generates N numbered channels of one type in one go (e.g. 16 × DigitalInput 24V labelled 1–16; ids di1…di16).
- **Ids** are generated (from manufacturer + part number, or from the connection/connector name, or type prefix + label for channels) and never change: sync and projects match on them.
- **Checks** (listed at the bottom; double-click jumps to the definition): **errors block saving** (no part number, connection/channel without a type, duplicate ids); **warnings** don't (a Supply without current draw, unknown type, the same pin used twice on one connector, a connector or "supplied by" that points nowhere, a voltage written in a way that compares differently, duplicate manufacturer + part number). The number of unverified definitions is shown too.
- Voltages are tidied as they are entered ("24 VDC" → "24V") so equal values compare equal.
- Editing the library never changes projects (their copies are updated later by "update from library").

Catalog data is **entered and maintained by hand**. The app ships with only a handful of example definitions, clearly marked as needing verification against Beckhoff and manufacturer documentation. No specs are made up.

## 6. Domain model

### Definitions (reusable) and instances (placed in a project)

| Entity | Purpose |
| --- | --- |
| `DeviceDefinition` | Manufacturer, part number, description, **category**, **order code**, **datasheet**, **verified** (by, date), notes, list of `ConnectorDefinition`s, list of `ConnectionDefinition`s |
| `ConnectionDefinition` | One requirement of a device: local ID, name, **interface type**, **attributes**, optional `currentDraw_mA` (Supply), optional **supplied by** (another connection of the device, power connections only), optional **connector + pins**, **wire**, notes |
| `HardwareDefinition` | A Beckhoff part (terminal, drive, coupler, supply terminal…): the same header fields as a device, connectors, list of `ChannelDefinition`s |
| `ChannelDefinition` | One resource on the hardware: local ID, number/label, **interface type**, **attributes**, whether it is exclusive, optional connector + pins (terminal points), wire, notes |
| `ConnectorDefinition` | A physical connector on a device or part: local ID, name as marked (e.g. "X1 EtherCAT IN"), type (e.g. "M12 A-coded 5-pin"), notes |
| `HardwareInstance` | A placed hardware part: ID, designation (e.g. "EL1809(1)"), definition ID, cabinet. **Its order among the cabinet's hardware is the E-bus order** |
| `Node` | A tree node: either a **group** (assembly/area/function, with children) or a **device** (a placed device: definition ID, cabinet override (§7), notes, reviewed flag). A device node's ID *is* the device's identity. Nesting can be any depth |
| `Cabinet` | An electrical cabinet (Main, UFF…) |
| `SupplyBus` | A DC supply rail, e.g. "Main 24V", "UFF 5V (EL9505)": voltage, cabinet, optional capacity |
| `Assignment` | One link from a device connection `(deviceInstanceId, connectionId)` to a target (§8) |

### Drives are hardware

AX8000 drives, EL72xx servo/stepper terminals and similar parts are `HardwareDefinition`s with channels, the same as I/O terminals. For example, an AX8206 has channel A and channel B, each with a motor-power channel, a feedback channel and digital inputs. A homing sensor can therefore be assigned to a drive input, as was done in the XM3.5 plan.

### Multi-wire interfaces

A connection describes a **functional interface**, not a single wire. An SSI encoder (Dat±, Clk±) is **one** connection that takes **one** EL5002 channel. A dual-channel E-stop is modeled as **two** TwinSAFE input connections, which matches how it gets wired.

### Connectors, pins and wires

Connectors belong to the device (or hardware part); each connection/channel can say which connector it is on and which pins it uses. This covers both cases met in practice:

- **One connector per interface:** e.g. a Beckhoff ASI motor with M12 "X1 EtherCAT IN" and "X2 EtherCAT OUT": one connection on each connector.
- **One connector, several interfaces:** e.g. a Domin S4 Pro servo valve with power, command and feedback on one circular connector: several connections point at the same connector, each with its own pins.
- **Flying leads:** no connector; the **wire** field holds the colour/marker (e.g. BK). Pins and wire can both be filled (pin 4 = BK).

Pins and wires are information only (they don't affect compatibility). They are recorded now so a cable/connector list or wiring output can be generated later without re-entering data.

## 7. Cabinet

The machine tree (where a device *is*) and cabinets (where it is *wired to*) are separate things.

- A tree group node can set a **default cabinet**. Devices below it inherit that default.
- Each device can **override** its cabinet. Example: a UFF device wired back to the Main cabinet.
- Counts and validation work from each device's **effective cabinet**. A warning appears if a device is assigned to hardware in a different cabinet.

## 8. Interfaces, attributes and compatibility

### Interface types (starting set; can be extended)

| Group | Types |
| --- | --- |
| Discrete | `DigitalInput`, `DigitalOutput` (standard, PNP/sourcing — the common case), `DigitalInputNPN`, `DigitalOutputNPN` (sinking). Direction is from the PLC's point of view. PNP and NPN are separate types, not an attribute, so a mismatch is simply a type mismatch |
| Analog | `AnalogInput`, `AnalogOutput` |
| Safety | `SafeInput`, `SafeOutput` (TwinSAFE; separate from standard I/O) |
| Feedback | `SSI`, `IncrementalEncoder`, `OCT`, `Resolver`, ... |
| Motion | `MotorPower` |
| Communication | `EtherCAT`, `IOLink`, `CANopen`, ... |
| Power | `Supply`, `Common` |

### Attributes

Each connection and each channel carries a small set of key/value attributes. The keys below are known in v1:

| Attribute | Applies to | Examples |
| --- | --- | --- |
| `voltage` | Digital, power, analog | `24V`, `5V`, `48V` |
| `signalRange` | Analog | `0-10V`, `0.5-4.5V`, `4-20mA` |
| `motorType` | MotorPower | `Servo`, `Stepper`, `Induction`, `Spindle`... |
| `feedback` | Motor/feedback | `OCT`, `SSI`, `Resolver`, `Incremental`... |
| `currentDraw_mA` | Supply connections | `35` |

### Compatibility rules

An assignment is allowed only when:

1. The interface types match (or are listed as compatible, e.g. an `SSI` connection on an `SSI` channel).
2. Every attribute that **both** sides define matches, or falls within the channel's range. A servo `MotorPower` connection can **never** go on a stepper channel. A `0.5-4.5V` analog signal can go on a `0-10V` input.
3. The channel is exclusive and not already taken, or the channel is shared.

If an attribute is **missing on either side**, the link is allowed but marked **Unverified**. Missing data is never assumed to be compatible. If a value is set and does not match, the link is **blocked**. The rules live in `CompatibilityService` and are unit tested.

### Shared resources

Some resources serve many devices: a CANopen master, an EtherCAT port feeding ASI8114 steppers, a supply bus. Their channels are marked **shared** (not exclusive). Many connections can link to them. They are counted and listed, but never "used up".

## 9. Power supply tracking

Every `Supply`/`Common` connection (+24V, 0V, +5V, 48V, …) is tracked and always ends up in exactly one state:

| State | Meaning | Example |
| --- | --- | --- |
| **Assigned to terminal point** | On a specific potential-distribution or supply terminal point | EL9184(1) +V point 3 |
| **On supply bus** | Tied straight to a DC rail | "UFF 24V" |
| **Supplied via interface** | Powered through another connection of the same device (set as **supplied by** on the connection in the library). Counts as supplied once that connection is assigned; until then it is "unsupplied (via …, not assigned)". It needs no terminal point, so it is left out of the I/O counts | Motor powered through its OCT drive cable; sensor powered from an IO-Link port |
| **Unsupplied** | None of the above. Shown as a problem | |

- A supply connection must match its target's voltage.
- Each supply bus and each supply terminal shows **total current draw** from the connections on it. Comparing that total against the capacity of the bus or supply is a planned addition (the capacity field exists from v1; the warning can come later).
- Tiny signal currents (a few mA on a transducer signal) are **not** tracked. Only supply connections have a current draw.

## 10. Assignment and reconciliation

**Never silently reshuffle channels.** Every assignment that is still valid is kept. Every change that removes an assignment is shown to the user.

| Action | Behavior |
| --- | --- |
| Add device | Its connections appear as unassigned/unsupplied |
| Add hardware | Its channels become available |
| Assign | Compatibility check (§8), blocked if the exclusive channel is taken |
| Unassign | Frees the channel; the connection becomes unassigned |
| Delete device / group | Confirm with a count of the affected devices and assignments, then free their channels |
| Delete hardware | Confirm, free its links, and mark the connections that were on it as unassigned |
| Rename / move device or group | All links kept (IDs do not change). Cabinet re-evaluated if the inherited default changes |
| Change device definition / "update from library" | Connections matched by local ID. Still compatible → kept (Unverified ones kept and shown yellow); removed or now incompatible → freed and reported before applying (§5) |
| Change hardware definition / "update from library" | Same, matched by channel ID; a channel made exclusive keeps only its first assignment |
| Reorder hardware within a bus | Order only; assignments are untouched |

All of the above go through services. Views never edit assignments or counts directly.

## 11. Copying subassemblies

### Duplicate

Select a node → **Duplicate** (toolbar or right-click):

- **A group:** a **deep, independent copy** of the subtree placed right after the original: new IDs for every node, the same definitions, notes and cabinet settings, **no assignments** (neither channels nor supply buses: a copy needs its own), "reviewed" cleared.
- A rename prompt with **find/replace** on names (e.g. "Left" → "Right") and a live old → new list. If the top name comes out unchanged it gets " (copy)".
- Each copied node quietly stores `copiedFrom: <ID of the original>`: the *first* node of its line, so copies of copies stay in the same family even if the original is deleted. This is a reference only, not a live link. Later edits to either side do not affect the other.
- **A single device:** a plain new device with the same definition (asks for a name). It is not tracked as a copy.

### Copy to…

Select a group → **Copy to…** (toolbar or right-click). One window: tick the target groups at the top (groups from the same original are listed first and already ticked; any group outside the source may be chosen, but not two nested in each other), each with its own find/replace for the names of added items (guessed from the group names: "Left Station" / "Right Station" → Left → Right). The change list below updates as targets are ticked.

- **Matching:** level by level. The children of two matched groups are paired by family (`copiedFrom ?? id`, so original ↔ copy in either direction, two copies of one original, copies of copies), ties broken by name, then by order. Leftovers are paired by name (as-is or with the find/replace applied), for groups that were built by hand; such a match records `copiedFrom` so it matches by family next time.
- **Change rows** (two-sided, coloured; each with a tick box):

  | Row | When | Default | Effect |
  | --- | --- | --- | --- |
  | **Add** (green) | in the source, not in the target | ticked | copied in, unassigned, renamed with find/replace |
  | **Move** (blue) | the source has the item under another group (also into a group this copy adds, or out of a removed one) | ticked | moved; **assignments kept** |
  | **Change definition** (blue) | the source device uses another definition | ticked | connections matched by ID: still-compatible assignments kept, the rest freed and listed |
  | **Remove (deleted in source)** (red) | target item copied from something that no longer exists outside the targets being updated | ticked | removed, its channels freed and listed |
  | **Only in target** (grey) | target item never in the source (e.g. a door switch only one side has) | **not ticked** | kept; tick to remove |

  So copying Left → Right never removes something added only to Right, and copying Right → Left adds Right's new item to Left.
- **Not touched on existing items:** names, notes, cabinet settings, reviewed flag, assignments (except as listed above).
- **Order:** the target's items are put in the source's order; items only in the target stay after their old neighbour.
- **Apply** asks for confirmation (with the number of removals) and then shows a summary of what was done and every assignment freed. There is no undo; reopening the saved file goes back.
- Limits: a deletion is only recognised as "deleted in source" if no other copy outside the ticked targets still has the item (update all copies together to pass a deletion on); supply-bus links are not copied (later: mirroring assignments onto matching hardware).

## 12. User interface

Based on `basic_wireframe.drawio`: two main panes, plus a details area.

```text
┌──────────────────────────────┬─────────────────────────────┐
│ [Tree] [I/O Count] [Problems]│ PLC Hardware (by cabinet/bus)│
│                              │  Main Cabinet / E-bus 1      │
│  Machine tree                │   EL1809(1)  12/16 used      │
│   or derived counts          │    ch1  Pendant Enable       │
│   or validation list         │    ch2  (free)               │
│                              │  ...                         │
├──────────────────────────────┴─────────────────────────────┤
│ Details: selected device (connections + status) or hardware │
└─────────────────────────────────────────────────────────────┘
```

- **Tree tab:** add, rename, delete, move (drag) groups and devices; Duplicate and Copy-to (toolbar and right-click menu); set the default cabinet on groups; "reviewed" checkbox on nodes.
- **I/O Count tab (derived, read-only):** totals per cabinet × interface type (required / assigned / unassigned), expandable to the list of devices behind each total. Filters for cabinet, subsystem, type and status.
- **Problems tab:** unassigned, unsupplied, unverified, incompatible, cross-cabinet and load errors. Double-click jumps to the item.
- **Hardware pane:** add hardware from the library to a cabinet/bus, reorder it (this is the E-bus order), see used/free per part, expand to channels.
- **Details:** the connection list for the selected device, with each connection's status and a "pick channel" dropdown that **only lists compatible free channels**. Dragging a connection onto a channel is a later nicety.
- **Library editor:** see §5. The device and hardware pick lists show the category and "(not verified)"; the device details have a **Datasheet** button when one is set.
- **Library sync / import review window** and **merge window:** see §5.
- **Notice bars** under the menu for things the user should act on (remote library unavailable or different, read-only data folder, settings not saved), each with its own buttons and a close (×).

Plain WPF controls. No styling work beyond being readable.

## 13. Outputs (generated, never edited)

- **I/O schedule CSV:** cabinet, bus position, hardware designation, channel, device path, connection, interface type, attributes, status. This replaces the "Card Channel Uses" page.
- **Hardware BOM CSV:** quantity by part number, per cabinet and in total.
- **Supply report:** each supply bus/terminal with its connected loads and total current.
- **Markdown summary** (optional): counts, problems, BOM, for reading without the app.

## 14. Build order

1. Solution, models with stable IDs, YAML save/load with the validation framework (§4), tests for round-tripping.
2. Machine tree: add, rename, delete, move; cabinets with inheritance.
3. Library: device and hardware definitions, editing *(library editor done)*, placing into a project.
4. Hardware pane: cabinets, buses, ordering, channel lists.
5. Assignment with `CompatibilityService`, the I/O Count tab and the Problems tab.
6. Power: supply buses, supply states, current totals.
7. Duplicate, then Copy-to *(done)*.
8. Library import/export and remote-library sync *(done)*; update-from-library reconciliation and save to library *(done)*.
9. CSV/Markdown outputs.

**First end-to-end slice:** add a 24V PNP sensor (`DigitalInput`) and an EL1809 → assign the sensor's DI to ch1 and its supply to a 24V bus → save → reopen → delete the sensor → ch1 is free and nothing else has changed.

## 15. Acceptance tests

- [ ] Tree three or more levels deep, with several instances of one library device.
- [ ] A device with mixed connection types; the I/O Count tab updates without any total being typed in.
- [ ] Two identical terminals whose channels can be told apart by instance.
- [ ] An assignment to an exclusive channel that is already taken is blocked.
- [ ] A **servo motor cannot be assigned to a stepper channel**; a missing attribute shows as Unverified.
- [ ] An NPN sensor (`DigitalInputNPN`) can't go on a standard (PNP) `DigitalInput` channel; a 24V supply can't go on a 5V bus.
- [ ] Deleting an assigned device frees its channels; all other assignments are unchanged.
- [ ] Renaming/moving a device keeps its links. Changing a group's default cabinet updates inherited devices and flags cross-cabinet links.
- [ ] Every supply connection is assigned, on a bus, via-interface or listed as unsupplied; bus current totals are correct. *(via-interface done and tested)*
- [x] Library editor: a 16-channel terminal can be created with the channel generator; connectors, pins, "supplied by" and the new header fields save and reload unchanged; editing one definition and saving leaves every other definition byte-for-byte the same; files without the new fields still load.
- [x] Library editor: errors (no part number, no type, duplicate ids) block saving; removing a connector or connection leaves no dangling references.
- [x] Duplicating "Left Station" gives an independent "Right Station" with no assignments.
- [x] Copy-to after adding a sensor to Left adds it, unassigned, to Right, and Right's existing assignments stay; a preview is shown first. Items only in Right are kept; items deleted from Left are removed (ticked by default); moved items keep their assignments.
- [x] Exporting a library and importing it into another library merges cleanly and asks about conflicts.
- [x] Copying the application folder to another location (or PC) keeps its library and settings; nothing is read from the user profile.
- [x] Sync: a change made on one side only is identified as such and suggested for copying; a deletion is never applied without an explicit choice; nothing is pushed by default on a first sync.
- [x] Sync: if the remote changes between the comparison and Apply, nothing is written and the changed items come back for review.
- [x] Sync: an item changed on both sides can be merged field by field; one-sided field changes are taken automatically.
- [x] An unreachable or broken remote library gives a notice with the reason and never blocks the app or changes the local library.
- [x] Changing a library definition does not change an existing project until "update from library" is run.
- [ ] Save/close/reopen keeps the tree, IDs, assignments and derived counts.
- [ ] A file with a duplicate ID, a dangling reference or broken YAML opens read-only with clear errors (or reports why it can't be opened); the original file is never overwritten.
- [ ] The exported I/O schedule and BOM agree with what the app shows.

## 16. Out of scope for v1

- Automatic hardware selection/optimization ("suggest cards for unassigned signals" is a possible later feature).
- E-bus current budget, power-supply sizing warnings (data fields exist; checks come later), SCCR, safety validation.
- Schematic/drawing generation, TwinCAT project or GVL generation (an optional per-connection `tag` field may be added to make this possible later).
- Pulling in manufacturer catalogs automatically.
- Multi-user editing, a server or database, undo/redo (desirable later).

The tool does the engineering bookkeeping. It does **not** certify that an electrical or safety design is correct.

## 17. Still open

- The exact attribute list per interface type, and the compatible-type table (settle during step 5, working from real XM3.5 devices).
- Whether `Common` (0V) connections need the same three-state tracking as `Supply`, or simply follow their supply.
- Whether drag-and-drop assignment is worth doing early.

## Appendix: file format

See `samples/demo.ioproj.yaml` for a real project file written by the app, and `PlcIoPlanner/Library/sample.iolib.yaml` for a library file. Both are plain YAML.

Notes on the format as implemented:

- Devices live directly in the `tree` (`kind: Device`, `definitionId`, optional `cabinetId` override). There is no separate device list.
- Hardware order within a cabinet is the E-bus order. Separate bus segments within a cabinet (e.g. EK1110 extensions) are not modelled yet.
- An assignment has `deviceId` + `connectionId`, then either `hardwareId` + `channelId` or `supplyBusId`.
- `definitions` holds the embedded copies of the library entries the project uses.
