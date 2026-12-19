using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

public class FileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("plcio-tests-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);
    private string PathFor(string name) => Path.Combine(_dir, name);

    [Theory]
    [InlineData("currentDraw_mA")]   // the documented key, written from now on
    [InlineData("currentDrawMA")]    // what older versions of the app wrote
    public void Current_draw_reads_both_spellings_and_writes_the_documented_one(string key)
    {
        var yaml = $"""
            schemaVersion: 1
            devices:
              - id: d
                partNumber: P
                connections:
                  - {"{"} id: s, name: +V, type: Supply, {key}: 35 {"}"}
            """;
        var r = FileService.ParseLibrary<LibraryFile>(yaml, "test");
        Assert.False(r.HasErrors, string.Join("\n", r.Problems));
        Assert.Equal(35, r.Value!.Devices[0].Connections[0].CurrentDraw_mA);

        var written = YamlFiles.ToYaml(r.Value);
        Assert.Contains("currentDraw_mA: 35", written);
        Assert.DoesNotContain("currentDrawMA", written);
    }

    [Theory]
    [InlineData("capacity_mA")]
    [InlineData("capacityMA")]
    public void Bus_capacity_reads_both_spellings_and_writes_the_documented_one(string key)
    {
        var bus = YamlFiles.FromYaml<SupplyBus>($"id: b\nname: Main 24V\nvoltage: 24V\n{key}: 5000\n", "test");
        Assert.Empty(bus.Problems);
        Assert.Equal(5000, bus.Value!.Capacity_mA);

        var written = YamlFiles.ToYaml(bus.Value);
        Assert.Contains("capacity_mA: 5000", written);
        Assert.DoesNotContain("capacityMA", written);
    }

    [Fact]
    public void Sample_library_loads_without_errors_or_warnings()
    {
        var r = FileService.LoadLibrary(Path.Combine(AppContext.BaseDirectory, "Library", "sample.iolib.yaml"));
        Assert.Empty(r.Problems);
        Assert.NotEmpty(r.Value!.Devices);
        Assert.NotEmpty(r.Value!.Hardware);
    }

    [Fact]
    public void Save_and_reopen_preserves_tree_ids_assignments_and_counts()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "Y Home");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1809"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");
        t.Assign.AssignToSupplyBus(a, "supply", t.Project.SupplyBuses[0]);
        a.Reviewed = true;
        var countsBefore = t.Analysis.Counts().Select(c => (c.Cabinet, c.Type, c.Required, c.Assigned, c.FreeChannels)).ToList();

        var path = PathFor("m.ioproj.yaml");
        FileService.SaveProject(t.Project, path);
        var r = FileService.LoadProject(path);

        Assert.Empty(r.Problems);
        var p = r.Value!;
        var ps = new ProjectService(p);
        var analysis = new AnalysisService(ps, new AssignmentService(ps));
        var a2 = ps.FindNode(a.Id)!;
        Assert.Equal("Machine / Station / Axis / Y Home", ps.PathText(a2));
        Assert.True(a2.Reviewed);
        Assert.Equal(2, p.Assignments.Count);
        Assert.Equal(countsBefore, analysis.Counts().Select(c => (c.Cabinet, c.Type, c.Required, c.Assigned, c.FreeChannels)).ToList());
    }

    [Fact]
    public void Saving_twice_keeps_a_backup_of_the_previous_file()
    {
        var t = new TestData();
        var path = PathFor("m.ioproj.yaml");
        FileService.SaveProject(t.Project, path);
        t.Project.Name = "Changed";
        FileService.SaveProject(t.Project, path);
        Assert.True(File.Exists(path + ".bak"));
        Assert.Contains("New Machine", File.ReadAllText(path + ".bak"));
        Assert.Contains("Changed", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Library_edits_do_not_change_a_project_that_already_uses_the_definition()
    {
        var t = new TestData();
        var libDef = YamlFiles.Clone(TestData.Dev("panasonic-gx-h8a-p"));
        t.Ps.AddDevice(t.ThreeLevelGroup(), libDef, "A");
        libDef.Connections.Clear();
        Assert.Equal(3, t.Ps.DeviceDef(libDef.Id)!.Connections.Count);
    }

    [Fact]
    public void Broken_yaml_reports_line_number_instead_of_throwing()
    {
        var path = PathFor("bad.ioproj.yaml");
        File.WriteAllText(path, "schemaVersion: 1\nname: x\ntree:\n  - id: a\n    name: [unclosed\n");
        var r = FileService.LoadProject(path);
        Assert.Null(r.Value);
        Assert.True(r.HasErrors);
        Assert.Contains("Line", r.Problems[0].Message);
    }

    [Fact]
    public void Unknown_key_reports_line_number()
    {
        var path = PathFor("bad.ioproj.yaml");
        File.WriteAllText(path, "schemaVersion: 1\nname: x\nbogusKey: 3\n");
        var r = FileService.LoadProject(path);
        Assert.True(r.HasErrors);
        Assert.StartsWith("Line 3", r.Problems[0].Message);
    }

    [Fact]
    public void Dangling_and_duplicate_references_are_reported()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var b = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "B");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");
        // Simulate hand edits: duplicate id, channel claimed twice, link to missing hardware.
        b.Id = a.Id;
        t.Project.Assignments.Add(new Assignment { DeviceId = a.Id, ConnectionId = "supply", HardwareId = "hw-nope", ChannelId = "x" });
        t.Project.Assignments.Add(new Assignment { DeviceId = a.Id, ConnectionId = "common", HardwareId = hw.Id, ChannelId = "di1" });

        var path = PathFor("m.ioproj.yaml");
        FileService.SaveProject(t.Project, path);
        var r = FileService.LoadProject(path);

        Assert.NotNull(r.Value);    // still readable, so it can be shown read-only
        var text = string.Join("\n", r.Problems);
        Assert.Contains("Duplicate id", text);
        Assert.Contains("unknown hardware 'hw-nope'", text);
        Assert.Contains("is also assigned to", text);
    }

    [Fact]
    public void Empty_children_lists_in_yaml_are_tolerated()
    {
        var path = PathFor("m.ioproj.yaml");
        File.WriteAllText(path, "schemaVersion: 1\nname: x\ntree:\n  - id: g1\n    name: G\n    kind: Group\n    children:\n");
        var r = FileService.LoadProject(path);
        Assert.Empty(r.Problems);
        Assert.Empty(r.Value!.Tree[0].Children);
    }
}
