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
- Can be edited in the app: add/edit/delete a definition and its connections or channels.
- **Export:** the whole library or the selected definitions, written to a `.iolib.yaml`.
- **Import:** a `.iolib.yaml` is merged in. If an ID already exists with different contents, the user picks *keep mine / take theirs / keep both (renamed)*. An item that is exactly the same is skipped.
- **Placing** a definition in a project copies it into the project file. Later library edits do **not** change existing projects.
- **Update from library:** an explicit action per definition. It shows the differences and then reconciles the affected assignments (§9).
- **Save to library:** a definition created or edited inside a project can be pushed back to the library.

Catalog data is **entered and maintained by hand**. The app ships with only a handful of example definitions, clearly marked as needing verification against Beckhoff and manufacturer documentation. No specs are made up.

## 6. Domain model

### Definitions (reusable) and instances (placed in a project)

| Entity | Purpose |
| --- | --- |
| `DeviceDefinition` | Manufacturer, part number, description, category, list of `ConnectionDefinition`s |
| `ConnectionDefinition` | One requirement of a device: local ID, name, **interface type**, **attributes**, optional `currentDraw_mA` for supply connections |
| `HardwareDefinition` | A Beckhoff part (terminal, drive, coupler, supply terminal…): part number, description, list of `ChannelDefinition`s, optional supply capacity |
| `ChannelDefinition` | One resource on the hardware: local ID, number/label, **interface type**, **attributes**, whether it is exclusive |
| `DeviceInstance` | A placed device: ID, name/designation, definition ID, cabinet (§7), notes, reviewed flag |
| `HardwareInstance` | A placed hardware part: ID, designation (e.g. "EL1809(1)"), definition ID, cabinet, bus, **position in bus order** |
| `Node` | A tree node: either a **group** (assembly/area/function, with children) or a **device** (points to a `DeviceInstance`). Nesting can be any depth |
| `Cabinet` | An electrical cabinet (Main, UFF…) |
| `Bus` | An ordered E-bus/EtherCAT segment within a cabinet. It holds hardware instances in order |
| `SupplyBus` | A DC supply rail, e.g. "Main 24V", "UFF 5V (EL9505)": voltage, cabinet, optional capacity |
| `Assignment` | One link from a device connection `(deviceInstanceId, connectionId)` to a target (§8) |

### Drives are hardware

AX8000 drives, EL72xx servo/stepper terminals and similar parts are `HardwareDefinition`s with channels, the same as I/O terminals. For example, an AX8206 has channel A and channel B, each with a motor-power channel, a feedback channel and digital inputs. A homing sensor can therefore be assigned to a drive input, as was done in the XM3.5 plan.

### Multi-wire interfaces

A connection describes a **functional interface**, not a single wire. An SSI encoder (Dat±, Clk±) is **one** connection that takes **one** EL5002 channel. Optionally, the wire/pin names can be listed on the connection for information only. A dual-channel E-stop is modeled as **two** TwinSAFE input connections, which matches how it gets wired.

## 7. Cabinet

The machine tree (where a device *is*) and cabinets (where it is *wired to*) are separate things.

- A tree group node can set a **default cabinet**. Devices below it inherit that default.
- Each device can **override** its cabinet. Example: a UFF device wired back to the Main cabinet.
- Counts and validation work from each device's **effective cabinet**. A warning appears if a device is assigned to hardware in a different cabinet.

## 8. Interfaces, attributes and compatibility

### Interface types (starting set; can be extended)

| Group | Types |
| --- | --- |
| Discrete | `DigitalInput`, `DigitalOutput` (from the PLC's point of view) |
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
| `logic` | Digital | `PNP`, `NPN` |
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
| **Supplied via interface** | Powered through another connection of the same device | Motor powered through its OCT drive cable; sensor powered from an IO-Link port |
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
| Change device definition / "update from library" | Connections matched by local ID. Matches that are still compatible are kept; changed or incompatible ones are flagged; removed ones are freed and reported |
| Change hardware definition | Same, matched by channel ID |
| Reorder hardware within a bus | Order only; assignments are untouched |

All of the above go through services. Views never edit assignments or counts directly.

## 11. Copying subassemblies

### Duplicate

Right-click a group → **Duplicate**:

- Makes a **deep, independent copy** of the subtree: new IDs for every node and device instance, the same definitions, **no channel assignments** (a copy needs its own channels).
- A rename prompt with find/replace on names (e.g. "Left" → "Right").
- Each copied node quietly stores `copiedFrom: <source node ID>`. This is a reference only, not a live link. Later edits to either side do not affect the other.

### Copy to…

Right-click a group → **Copy to…** → choose one or more target groups (copies of it are suggested first; any group may be chosen):

- Makes the targets' structure match the source: devices and subgroups added, removed or changed definition.
- Source and target items are matched through `copiedFrom` lineage, falling back to relative name/path.
- **Matched items keep their existing assignments** if those are still compatible. New items come in unassigned. Removed items release their channels.
- A **preview** listing everything that will be added, removed, changed or unlinked is shown before anything is applied.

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

- **Tree tab:** add, rename, delete, move (drag) groups and devices; Duplicate and Copy-to; set the default cabinet on groups; "reviewed" checkbox on nodes.
- **I/O Count tab (derived, read-only):** totals per cabinet × interface type (required / assigned / unassigned), expandable to the list of devices behind each total. Filters for cabinet, subsystem, type and status.
- **Problems tab:** unassigned, unsupplied, unverified, incompatible, cross-cabinet and load errors. Double-click jumps to the item.
- **Hardware pane:** add hardware from the library to a cabinet/bus, reorder it (this is the E-bus order), see used/free per part, expand to channels.
- **Details:** the connection list for the selected device, with each connection's status and a "pick channel" dropdown that **only lists compatible free channels**. Dragging a connection onto a channel is a later nicety.
- **Library window:** browse, edit, import and export definitions.

Plain WPF controls. No styling work beyond being readable.

## 13. Outputs (generated, never edited)

- **I/O schedule CSV:** cabinet, bus position, hardware designation, channel, device path, connection, interface type, attributes, status. This replaces the "Card Channel Uses" page.
- **Hardware BOM CSV:** quantity by part number, per cabinet and in total.
- **Supply report:** each supply bus/terminal with its connected loads and total current.
- **Markdown summary** (optional): counts, problems, BOM, for reading without the app.

## 14. Build order

1. Solution, models with stable IDs, YAML save/load with the validation framework (§4), tests for round-tripping.
2. Machine tree: add, rename, delete, move; cabinets with inheritance.
3. Library: device and hardware definitions, editing, placing into a project.
4. Hardware pane: cabinets, buses, ordering, channel lists.
5. Assignment with `CompatibilityService`, the I/O Count tab and the Problems tab.
6. Power: supply buses, supply states, current totals.
7. Duplicate, then Copy-to.
8. Library import/export and update-from-library reconciliation.
9. CSV/Markdown outputs.

**First end-to-end slice:** add a 24V PNP sensor and an EL1809 → assign the sensor's DI to ch1 and its supply to a 24V bus → save → reopen → delete the sensor → ch1 is free and nothing else has changed.

## 15. Acceptance tests

- [ ] Tree three or more levels deep, with several instances of one library device.
- [ ] A device with mixed connection types; the I/O Count tab updates without any total being typed in.
- [ ] Two identical terminals whose channels can be told apart by instance.
- [ ] An assignment to an exclusive channel that is already taken is blocked.
- [ ] A **servo motor cannot be assigned to a stepper channel**; a missing attribute shows as Unverified.
- [ ] A PNP sensor can't go on an NPN-only input; a 24V supply can't go on a 5V bus.
- [ ] Deleting an assigned device frees its channels; all other assignments are unchanged.
- [ ] Renaming/moving a device keeps its links. Changing a group's default cabinet updates inherited devices and flags cross-cabinet links.
- [ ] Every supply connection is assigned, on a bus, via-interface or listed as unsupplied; bus current totals are correct.
- [ ] Duplicating "Left Station" gives an independent "Right Station" with no assignments.
- [ ] Copy-to after adding a sensor to Left adds it, unassigned, to Right, and Right's existing assignments stay; a preview is shown first.
- [ ] Exporting a library and importing it into another library merges cleanly and asks about conflicts.
- [ ] Changing a library definition does not change an existing project until "update from library" is run.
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
- Where shared libraries live (a network folder or a Git repo); this is only a process question, the app just reads and writes files.

## Appendix: illustrative YAML

*Shape only. The part data is simplified and unverified.*

```yaml
# example.ioproj.yaml
schemaVersion: 1
name: XM3.5
cabinets:
  - id: cab-main
    name: Main Cabinet
  - id: cab-uff
    name: UFF Cabinet
supplyBuses:
  - id: sb-main-24v
    name: Main 24V
    cabinetId: cab-main
    voltage: 24V
    capacity_mA: 10000
buses:
  - id: bus-main
    name: Main E-bus
    cabinetId: cab-main
    hardware: [hw-el1809-1]          # order = E-bus order
tree:
  - id: n-column
    name: Column
    kind: group
    defaultCabinetId: cab-main
    children:
      - id: n-y-axis
        name: Y Axis
        kind: group
        children:
          - id: n-y-home
            kind: device
            deviceId: d-y-home
devices:
  - id: d-y-home
    name: Y Homing Sensor
    definitionId: panasonic-gx-h8a-p
    # cabinetId omitted -> inherited from tree
hardware:
  - id: hw-el1809-1
    designation: EL1809(1)
    definitionId: beckhoff-el1809
    cabinetId: cab-main
assignments:
  - deviceId: d-y-home
    connectionId: out
    target: { hardwareId: hw-el1809-1, channelId: di1 }
  - deviceId: d-y-home
    connectionId: supply
    target: { supplyBusId: sb-main-24v }
definitions:                          # embedded copies of the library items used
  devices:
    - id: panasonic-gx-h8a-p
      manufacturer: Panasonic
      partNumber: GX-H8A-P
      connections:
        - { id: out,    name: Output, type: DigitalInput, attributes: { voltage: 24V, logic: PNP } }
        - { id: supply, name: +V,     type: Supply,       attributes: { voltage: 24V }, currentDraw_mA: 15 }
        - { id: common, name: 0V,     type: Common,       attributes: { voltage: 24V } }
  hardware:
    - id: beckhoff-el1809
      partNumber: EL1809
      description: 16-ch digital input 24V
      channels:
        - { id: di1, number: 1, type: DigitalInput, attributes: { voltage: 24V, logic: PNP } }
        # ... di2..di16
```
