# Beckhoff I/O Planner — Development Brief

**Purpose:** Implementation handoff for Codex, Claude, or a human developer.  
**Status:** Initial project direction and recommended MVP architecture, based on the design discussion.  
**Date:** December 17, 2026

## 1. Problem and objective

The current machine electrical planning process is performed manually in Draw.io. The XM3.5 example (`Beckhoff_Components.drawio`) progresses through the following stages:

1. Define the machine's components in a hierarchical list of assemblies, subsystems, and devices.
2. Determine the electrical connections and I/O requirements of each device.
3. Consolidate and count requirements by signal type and electrical cabinet.
4. Select Beckhoff hardware and determine where each connection or signal will be assigned.

Changes to the device list currently require manually revising multiple downstream lists and counts. This is time-consuming and can cause discrepancies, missing signals, and outdated hardware selections.

Build a small, native Windows desktop application that makes the **machine device list and channel assignments the source of truth**, with all downstream summaries generated from that data.

The user will select the Beckhoff hardware manually. The application should make it easy to assign device signals to compatible channels, keep assignments consistent when devices or terminals change, and identify unassigned requirements. **Automatic selection or optimization of the Beckhoff hardware BOM is not a requirement for the MVP.**

## 2. Design direction and technology stack

The priority is development speed, usability, and straightforward maintenance, not an enterprise architecture or a highly polished interface.

| Area | Recommended choice |
| --- | --- |
| Language | C# |
| Desktop UI | WPF (Windows native desktop application) |
| Runtime | .NET 10 LTS |
| IDE | Visual Studio 2026; .NET desktop development workload |
| Architecture | Lightweight MVVM, with pragmatic code-behind where useful |
| MVVM helpers | `CommunityToolkit.Mvvm` (observable properties and relay commands) |
| Project storage | Human-readable YAML files |
| YAML serialization | `YamlDotNet` |
| Tests | A small unit-test project (e.g., xUnit) for non-UI logic |

WPF is the latest recommended direction, rather than an irrevocable choice. WinForms was considered for fastest prototyping, and WinUI 3 for its modern appearance. WPF offers a good balance because the primary device list will be hierarchical, and WPF has both hierarchical data binding and built-in editable data grids.

Use a single WPF application project initially, plus a test project if practical. Avoid a DI container, Prism, ReactiveUI, a multi-project Clean Architecture, SQL/ORM dependencies, and complex event sourcing unless a later requirement justifies them. Use ordinary C# classes and services. Keep electrical allocation and reconciliation logic out of the UI layer.

Suggested structure (names are proposals):

```text
IOPlanner.sln
├── IOPlanner/
│   ├── Models/
│   ├── ViewModels/
│   ├── Views/
│   ├── Services/
│   │   ├── DeviceService.cs
│   │   ├── AssignmentService.cs
│   │   └── ProjectFileService.cs
│   ├── MainWindow.xaml
│   ├── MainWindow.xaml.cs
│   └── App.xaml
└── IOPlanner.Tests/
```

Use `ObservableCollection<T>`, `ObservableObject`, `[ObservableProperty]` and `[RelayCommand]` where they simplify binding. Code-behind is acceptable for view-specific behaviors such as TreeView selection, context menus, drag-and-drop, and dialogs. Leave the actual device mutation, assignment, and validation operations in testable C# classes.

## 3. User workflow and interface

The first column of the Draw.io diagram should remain a **tree**, not a flat table. It represents a machine hierarchy with potentially arbitrary depth.

Example hierarchy, adapted from the XM3.5 planning diagram:

```text
XM3.5
├── UFF
│   ├── Main Station
│   │   ├── Feeding
│   │   │   ├── AM8033 servo
│   │   │   ├── Drive
│   │   │   └── Fenac encoders
│   │   └── Clamping
│   │       ├── Load cells
│   │       └── ElectroCraft steppers
│   └── Support Stations
│       └── Station Positioning
│           ├── ASI8114 integrated steppers
│           └── Homing sensors
├── Monument
│   ├── Y Axis
│   ├── Z Axis
│   ├── A Axis
│   └── Spindle
├── Tool Changer
├── HMI
└── Enclosure
```

This is an organizational example, not a current or validated machine BOM.

### Main views

- **Machine tree:** WPF `TreeView` with `HierarchicalDataTemplate`. Add, rename, remove, and move assemblies/subsystems and devices. Allow arbitrary nesting. Provide an easy way to create multiple separately identifiable instances of the same device.
- **Selected-device editor:** Basic device information, part number, installation/cabinet information, and a list of its electrical connection requirements. Use ordinary WPF controls and a `DataGrid` where useful.
- **Signal requirements:** Consolidated, automatically derived list of device signals, filtered by cabinet, subsystem, signal type, or assignment status. Allow channel selection from compatible, available channels.
- **Selected hardware:** Manually add/remove Beckhoff terminal instances, group them by cabinet, inspect channels, occupied/free counts, linked signals, and spare capacity.
- **Summary and validation:** Required versus assigned signals, free capacity, unassigned/invalid connections, and generated hardware BOM.

These can be tabs or panes in a single main window. Start with the machine tree, selected-device editor, and assignment view; add the others incrementally. Do not overbuild UI styling or navigation.

## 4. Core domain model

Keep reusable definitions separate from installed instances. Use stable stored IDs rather than names, indices, or paths as the primary reference. Renaming or moving an item in the tree must not invalidate its assignments.

| Entity | Responsibility |
| --- | --- |
| `MachineProject` | Project metadata, machine tree, cabinets, installed devices/hardware, definitions and assignments |
| `MachineNode` | Assembly/subsystem node or reference to an installed device; supports recursive children |
| `DeviceDefinition` | Reusable manufacturer/part number, description and connection definitions |
| `DeviceInstance` | Individually identifiable installed device referencing a definition; designation, cabinet/location, optional instance-specific configuration |
| `ConnectionDefinition` | A named connection requirement or interface, with stable local ID, type and optional electrical characteristics |
| `TerminalDefinition` (or `HardwareDefinition`) | Reusable Beckhoff part definition with available channels/interfaces and optional electrical limits |
| `TerminalInstance` (or `HardwareInstance`) | A particular Beckhoff module, cabinet location and designation |
| `ChannelDefinition` / `TerminalChannel` | Identifiable channel or resource on a module, with supported signal/interface characteristics |
| `ChannelAssignment` | Link from a specific installed device connection to a particular installed hardware channel |

A practical first implementation can identify connection endpoints using `(deviceInstanceId, connectionDefinitionId)` and channel endpoints using `(terminalInstanceId, channelId)`. If the application supports repeated per-device channels or configurable interfaces, give each instantiated requirement its own durable ID as needed. A project may contain many identical parts, with distinct instance IDs and independently assigned connections.

Do not treat a motor, drive, encoder, safety device, or power terminal as necessarily equivalent to a simple digital I/O module. Generic interface/resource definitions should permit later expansion.

### Connection modeling

Use collections of typed connections instead of fixed properties such as `DigitalInput1`, `DigitalInput2`, or `AnalogInput1`. Devices may require zero, one, or many connections of different types.

Relevant types include:

- Digital input/output (direction from PLC perspective; distinguish field device input/output in labels).
- Analog input/output (with optional voltage/current ranges).
- Safety input/output (distinct from standard I/O).
- SSI and incremental encoder interfaces.
- IO-Link, EtherCAT, CANopen, OCT, or other communication/drive interfaces.
- Power supply and common/return connections.

Power distribution, physical pins, bus-level resources and functional I/O are not identical. Avoid assuming all resources are exclusive single PLC channels (e.g., a CANopen bus may serve multiple devices). For the MVP, focus on one-to-one logical signal/channel assignments, with non-channel resources represented or flagged separately. The exact treatment of power terminals, multi-pin interfaces and shared buses is an open decision.

Optional, type-specific electrical metadata may include voltage, signal range, PNP/NPN, current, encoder interface type, etc. Missing compatibility data must be shown as unknown, not assumed to mean compatible. Start with a small, manually maintained catalog; do not fabricate specifications for actual hardware.

## 5. Assignment and reconciliation behavior

**Preserve every still-valid existing assignment. Never silently reshuffle channels to fill gaps.**

| Action | Required behavior |
| --- | --- |
| Add a device | Derive its required connections and identify new unassigned signals |
| Add a terminal | Expose its channels as available for assignment |
| Assign a signal | Check compatibility and prevent duplicate ownership of an exclusive channel |
| Unassign a signal | Release that channel and mark the requirement unassigned |
| Delete a device | Remove its active requirements and assignments; release its occupied channels |
| Delete a subsystem | Confirm deletion, then handle all descendant devices and release their assignments |
| Delete a terminal | Release the affected assignments and flag the surviving signals as unassigned |
| Rename or move a device | Preserve assignments using stable IDs; reevaluate cabinet/location constraints if applicable |
| Replace a device definition | Reconcile connections using stable identities or explicit mapping; preserve compatible links, flag changed or ambiguous links |
| Change a terminal definition | Revalidate its existing assignments; preserve compatible links and flag missing or incompatible channels |
| Open a project | Validate references, uniqueness, schema version, and stored assignments; report errors clearly |

Perform these operations centrally through services or domain operations, then update/notify the observable view state. Do not maintain independent editable copies of signals, counts, or assignments in different views.

Changes that remove existing assignments should be visible to the user. A full revision history or undo/redo system is desirable later, but is not required for the first working version. Never silently drop malformed or incompatible data when loading a file; report it for resolution.

## 6. Storage format and project portability

The project should be human-readable without the application. YAML is preferred to JSON because of its less cluttered syntax, hierarchical structure and support for variable-sized collections. SQL is not needed for the first version. Use `YamlDotNet` rather than implementing a parser.

Recommended storage:

- One self-contained YAML project file per machine.
- Optional separate YAML files containing reusable field-device and Beckhoff component definitions, available for import/reuse across machines.
- Embed a snapshot of each definition used by a project, or an explicit version that is locally available, so the project can be understood independently and historical projects do not change when a shared library is edited. Prefer embedded snapshots for portability.
- Include a `schemaVersion` for future migrations and explicit `notes` fields for engineering comments. Ordinary object serialization may not preserve hand-written YAML comments or custom formatting.
- Use consistent naming, ordering, and indentation for readable Git/Azure DevOps diffs.
- Save using a temporary file and a safe replacement step to minimize risk of corruption. Validate on load, report meaningful errors, and avoid overwriting an unreadable file.

Illustrative YAML structure (not a final schema or verified electrical catalog):

```yaml
schemaVersion: 1
name: Example machine

cabinets:
  - id: main
    name: Main Cabinet

machineTree:
  - id: monument
    name: Monument
    kind: assembly
    children:
      - id: y-axis
        name: Y Axis
        kind: assembly
        children:
          - id: y-home-node
            kind: device
            deviceId: y-home

deviceDefinitions:
  - id: generic-proximity-sensor
    manufacturer: Example
    partNumber: PROX-24
    connections:
      - id: output
        name: Sensor output
        type: DigitalInput
        voltageV: 24
      - id: supply
        name: Supply
        type: Power
        voltageV: 24
      - id: common
        name: Common
        type: Common
        voltageV: 0

devices:
  - id: y-home
    name: Y Axis Home Sensor
    definitionId: generic-proximity-sensor
    cabinetId: main

terminalDefinitions:
  - id: example-di-module
    manufacturer: Example
    partNumber: DI-2
    channels:
      - id: di1
        number: 1
        type: DigitalInput
      - id: di2
        number: 2
        type: DigitalInput

terminals:
  - id: module-01
    definitionId: example-di-module
    cabinetId: main

assignments:
  - deviceId: y-home
    connectionId: output
    terminalId: module-01
    channelId: di1
```

The example uses fictitious part numbers and a simplified channel model. The supply and common requirements remain separately visible even when the digital input has been assigned. The file should store facts and links, not authoritative manually entered totals.

Generate summaries from the actual device instances and their connections and the actual terminal capacities and assignments. A signal count should never require the user to edit an independent total.

For non-users of the application, provide generated **CSV I/O schedules** (easy to review in Excel) and/or **Markdown reports** grouped by cabinet, module or subsystem. These are outputs, not independent editable sources of truth. Useful summaries include required/assigned/unassigned counts by type, total/used/free capacity by module, and BOM quantities grouped by part number and cabinet.

## 7. MVP scope and implementation sequence

1. Create a .NET 10 WPF application with CommunityToolkit.Mvvm and YamlDotNet. Establish plain models and stable ID references.
2. Implement new/open/save project, the recursive machine tree, and basic assembly/device add, edit, remove and move operations.
3. Implement a small reusable device definition library and editable connection lists. Derive consolidated requirements automatically.
4. Add a small manually curated terminal definition library, installed module instances, and a channel list.
5. Implement explicit assignment/unassignment, available-channel filtering, and reconciliation on device/module edits or deletion.
6. Implement validation and derived counts; show unassigned and incompatible entries prominently.
7. Generate the hardware BOM and CSV/Markdown reports; ensure the saved YAML can be understood without the application.

Build a usable end-to-end slice early: add one simple digital sensor, choose a digital input module, assign one channel, save/reopen, remove the sensor, and verify the channel is freed. Extend the model/UI incrementally after this works.

### Acceptance tests for the initial application

- [ ] Create a machine with at least three hierarchical levels and multiple instances of a reusable device.
- [ ] Add a device with several differently typed connections; confirm the requirements are derived without manually keeping counts.
- [ ] Manually add two identical terminals and distinguish their channels by instance.
- [ ] Assign two device signals to different valid channels; reject an attempted duplicate assignment to an exclusive channel.
- [ ] Delete one assigned device and confirm its channel becomes free while all unrelated assignments remain unchanged.
- [ ] Add a new device and confirm it appears as unassigned without disturbing existing assignments.
- [ ] Rename/move a device within the tree and confirm its identity and valid links persist.
- [ ] Replace a device or terminal and confirm incompatible/ambiguous links are identified rather than silently reassigned.
- [ ] Remove a terminal and confirm the surviving connected signals need assignment again.
- [ ] Save, close and reopen a YAML project; confirm hierarchy, definitions, IDs, assignments and derived counts are preserved.
- [ ] Load an invalid project with a dangling or duplicate reference; confirm a clear validation error is presented.
- [ ] Export a usable schedule/BOM that agrees with the current project data.

Use unit tests for assignment invariants, deletion/reconciliation and YAML round trips where practical. Manual UI testing is still needed.

## 8. Out of scope for the first version

- Automatic hardware BOM selection and optimization.
- Automated electrical schematics or drawing integration.
- Direct TwinCAT project generation, ADS linking, XCAD/AutomationML or drive configuration.
- Comprehensive electrical engineering, safety, power supply, E-bus, topology or SCCR validation.
- Automatic downloading or parsing of manufacturer data/catalogs.
- Multi-user simultaneous editing, a central database, cloud services, full revision control, and elaborate dashboards.

The tool assists engineering bookkeeping and does not certify that a machine's electrical or safety design is correct. Final electrical suitability must be verified against manufacturer documentation and applicable requirements.

## 9. Open questions and decisions to confirm later

- Should the model track individual physical pins/wires, functional signals/interfaces, or both? Start with functional requirements and track supply/common separately unless the user requests deeper wiring planning.
- How should configurable devices, interface modes, quantity-based creation of device instances, and reusable multi-device assemblies work?
- Which electrical metadata is mandatory for compatibility, and which connections may be assigned with an explicit engineering-review warning?
- Should cabinet grouping refer to the device location, the associated I/O cabinet, or both? The machine subsystem hierarchy must not be conflated with the electrical cabinet organization.
- How should power distribution, multi-channel safety interfaces, shared communication buses and drives be modeled beyond the MVP?
- Will engineers manually edit YAML or principally read it? How should invalid manual edits and schema migrations be handled?
- Do component libraries need their own editor in the MVP, or is importing/editing YAML definitions sufficient initially?
- Is generated Markdown, CSV, or both the preferred team deliverable?

## 10. Instructions for the initial coding agent

Treat Sections 1–8 as the intended development direction; Section 9 records open design decisions, not additional mandatory features. Prefer incremental delivery of a working application over speculative abstractions. Inspect the existing repository if one is provided before creating a new structure. If starting from scratch, establish the smallest runnable WPF application and demonstrate the end-to-end assignment and save/load workflow first.

Keep the domain model independent of WPF controls and storage implementation details where practical, but do not create unnecessary interfaces/projects solely for architectural purity. Preserve stable IDs and avoid destructive automatic reassignment. Be explicit about assumptions, especially where real Beckhoff product specifications have not been verified. Report tests run and any Windows-specific build or UI verification that could not be performed in the development environment.

