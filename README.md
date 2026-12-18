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
| `%APPDATA%\PlcIoPlanner\library.iolib.yaml` | Your working library; created from `PlcIoPlanner/Library/sample.iolib.yaml` on first run. Edit it in a text editor for now, then use **Library → Reload library** |

The sample library is starter data entered by hand. **Verify every part against manufacturer documentation.**

## Code layout

- `PlcIoPlanner/Models` – plain classes that are saved to YAML; the UI binds to them directly.
- `PlcIoPlanner/Services` – all rules: compatibility, assignment, validation, counts, file I/O. No WPF here.
- `PlcIoPlanner/MainWindow.xaml(.cs)`, `Views/` – UI. Event handlers call a service, then `Changed()` refreshes every view.
- `PlcIoPlanner.Tests` – xUnit tests for the services.
