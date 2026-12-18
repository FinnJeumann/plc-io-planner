# PLC I/O Planner

Windows desktop tool for planning machine I/O and Beckhoff hardware. You enter the device tree, the hardware and the channel assignments; counts, free capacity, unassigned/unsupplied signals and compatibility problems are worked out automatically. See [docs/REQUIREMENTS.md](docs/REQUIREMENTS.md).

## Build and run

Requires the .NET 10 SDK (or Visual Studio 2026 with the .NET desktop workload).

```
dotnet build
dotnet test
dotnet run --project PlcIoPlanner -- samples/demo.ioproj.yaml
```

Or open `PlcIoPlanner.slnx` in Visual Studio and press F5.

## Files

| File | What it is |
| --- | --- |
| `*.ioproj.yaml` | A machine project (tree, hardware, assignments, embedded definitions) |
| `*.iolib.yaml` | A library of reusable device and hardware definitions |

Everything the app keeps for itself is in a `Data` folder next to `PlcIoPlanner.exe`:

| File | What it is |
| --- | --- |
| `Data\library.iolib.yaml` | The local library; created from `Library\sample.iolib.yaml` on first run. Edit it in a text editor for now, then use **Library → Reload library** |
| `Data\settings.yaml` | Remote library path and the last project folder |
| `Data\sync-base.iolib.yaml` | The remote library as it was at the last sync; lets the app tell who changed what |
| `Data\Projects\` | Where the project Open/Save dialogs start the first time |

The sample library is starter data entered by hand. **Verify every part against manufacturer documentation.**

## Sharing with colleagues

- **Give them the app:** copy the whole build folder (e.g. `PlcIoPlanner\bin\Release\net10.0-windows\`), `Data` folder included, to a flash drive. They run `PlcIoPlanner.exe` from wherever they put it, and get your library and settings. They need the .NET 10 Desktop Runtime installed.
- **Shared library:** put a library on a network drive and point each copy at it with **Library → Remote library settings** (if the file doesn't exist yet, the app offers to create it from your library). At start-up the app compares it with the local library and shows a notice if they differ. **Review…** lists every difference: choose per item to copy it either way, merge it, or ignore it, then **Apply**. Nothing changes without Apply, and Apply re-reads the shared file first, so it never overwrites a change someone made in the meantime.
- **One-off exchange:** **Library → Export library** writes a copy of your library; **Library → Import from library file** compares any library file with yours and lets you pick what to copy in.

When running from Visual Studio / `dotnet run`, the `Data` folder is in `PlcIoPlanner\bin\Debug\net10.0-windows\`.

## Code layout

- `PlcIoPlanner/Models` – plain classes that are saved to YAML; the UI binds to them directly.
- `PlcIoPlanner/Services` – all rules: compatibility, assignment, validation, counts, file I/O. No WPF here.
- `PlcIoPlanner/MainWindow.xaml(.cs)`, `Views/` – UI. Event handlers call a service, then `Changed()` refreshes every view.
- `PlcIoPlanner.Tests` – xUnit tests for the services.
