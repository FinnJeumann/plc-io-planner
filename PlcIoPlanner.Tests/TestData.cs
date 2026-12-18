using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

/// <summary>Builds small projects from the sample library for tests.</summary>
public class TestData
{
    public static readonly LibraryFile Library = LoadSampleLibrary();

    private static LibraryFile LoadSampleLibrary()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Library", "sample.iolib.yaml");
        var r = FileService.LoadLibrary(path);
        Assert.False(r.HasErrors, string.Join("\n", r.Problems));
        return r.Value!;
    }

    public static DeviceDefinition Dev(string id) => Library.Devices.Single(d => d.Id == id);
    public static HardwareDefinition Hw(string id) => Library.Hardware.Single(h => h.Id == id);

    public Project Project { get; } = ProjectService.NewProject();
    public ProjectService Ps { get; }
    public AssignmentService Assign { get; }
    public AnalysisService Analysis { get; }
    public string MainCabinet => Project.Cabinets[0].Id;

    public TestData()
    {
        Ps = new ProjectService(Project);
        Assign = new AssignmentService(Ps);
        Analysis = new AnalysisService(Ps, Assign);
    }

    /// <summary>Machine / Station / Axis groups, with the cabinet set on the top group.</summary>
    public Node ThreeLevelGroup()
    {
        var machine = Ps.AddGroup(null, "Machine");
        machine.CabinetId = MainCabinet;
        var station = Ps.AddGroup(machine, "Station");
        return Ps.AddGroup(station, "Axis");
    }
}
