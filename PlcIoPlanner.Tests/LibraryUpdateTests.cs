using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

public class LibraryUpdateTests
{
    private const string Prox = "panasonic-gx-h8a-p";
    private const string Valve = "generic-solenoid-24v";

    /// <summary>A project with two prox sensors on an EL1008 (ch 1 and 8), their +V on the Main 24V bus, and a library copy to edit.</summary>
    private static (TestData t, LibraryUpdateService svc, LibraryFile lib, Node s1, Node s2, HardwareInstance el1008) Setup()
    {
        var t = new TestData();
        var svc = new LibraryUpdateService(t.Ps, t.Assign);
        var lib = YamlFiles.Clone(TestData.Library);
        var g = t.ThreeLevelGroup();
        var s1 = t.Ps.AddDevice(g, TestData.Dev(Prox), "Sensor 1");
        var s2 = t.Ps.AddDevice(g, TestData.Dev(Prox), "Sensor 2");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(s1, "out", hw, "di1");
        t.Assign.AssignToChannel(s2, "out", hw, "di8");
        t.Assign.AssignToSupplyBus(s1, "supply", t.Project.SupplyBuses[0]);
        return (t, svc, lib, s1, s2, hw);
    }

    private static DeviceDefinition LibDev(LibraryFile lib, string id) => lib.Devices.Single(d => d.Id == id);

    [Fact]
    public void Same_as_library_lists_nothing()
    {
        var (_, svc, lib, _, _, _) = Setup();
        Assert.Empty(svc.Compare(lib));
        Assert.Equal(0, svc.CountDifferences(lib));
    }

    [Fact]
    public void Added_connection_updates_the_project_and_keeps_every_assignment()
    {
        var (t, svc, lib, _, _, _) = Setup();
        LibDev(lib, Prox).Connections.Add(new ConnectionDefinition { Id = "teach", Name = "Teach input", Type = InterfaceTypes.DigitalOutput });

        var items = svc.Compare(lib);
        var item = Assert.Single(items);
        Assert.Equal(DefUpdateAction.UpdateProject, item.Action);
        Assert.Empty(item.Effects.Freed);
        Assert.Equal(2, item.UsedBy.Count);
        Assert.Equal(1, svc.CountDifferences(lib));

        var r = svc.Apply(items);
        Assert.Equal(1, r.Updated);
        Assert.Contains(t.Ps.DeviceDef(Prox)!.Connections, c => c.Id == "teach");
        Assert.Equal(3, t.Project.Assignments.Count);
        Assert.Empty(svc.Compare(lib));
        // The project holds a copy, not the library's object.
        Assert.NotSame(LibDev(lib, Prox), t.Ps.DeviceDef(Prox));
    }

    [Fact]
    public void Removed_or_retyped_connection_frees_its_assignments_only()
    {
        var (t, svc, lib, s1, s2, _) = Setup();
        var def = LibDev(lib, Prox);
        def.Connections.Single(c => c.Id == "out").Type = InterfaceTypes.DigitalInputNPN;   // now Blocked on the EL1008

        var item = Assert.Single(svc.Compare(lib));
        Assert.Equal(2, item.Effects.Freed.Count);
        Assert.Equal("Loss", item.Category);

        var r = svc.Apply([item]);
        Assert.Equal(2, r.Freed.Count);
        Assert.Contains(r.Freed, f => f.Contains("Sensor 1") && f.Contains("EL1008"));
        Assert.Null(t.Assign.Find(s1.Id, "out"));
        Assert.Null(t.Assign.Find(s2.Id, "out"));
        Assert.NotNull(t.Assign.Find(s1.Id, "supply"));   // the bus link still fits
    }

    [Fact]
    public void Changed_supply_voltage_is_rechecked_against_the_bus()
    {
        var (t, svc, lib, s1, _, _) = Setup();
        LibDev(lib, Prox).Connections.Single(c => c.Id == "supply").Attributes[AttributeKeys.Voltage] = "12V";

        var item = Assert.Single(svc.Compare(lib));
        var freed = Assert.Single(item.Effects.Freed);
        Assert.Equal("supply", freed.ConnectionId);
        svc.Apply([item]);
        Assert.Null(t.Assign.Find(s1.Id, "supply"));
        Assert.NotNull(t.Assign.Find(s1.Id, "out"));
    }

    [Fact]
    public void Removed_attribute_keeps_the_assignment_and_reports_it_unverified()
    {
        var (t, svc, lib, s1, _, _) = Setup();
        LibDev(lib, Prox).Connections.Single(c => c.Id == "out").Attributes.Remove(AttributeKeys.Voltage);

        var item = Assert.Single(svc.Compare(lib));
        Assert.Empty(item.Effects.Freed);
        Assert.Equal(2, item.Effects.NowUnverified.Count);
        Assert.Contains("unverified", item.ImpactText);
        svc.Apply([item]);
        Assert.NotNull(t.Assign.Find(s1.Id, "out"));
    }

    [Fact]
    public void Hardware_channel_removed_frees_only_what_was_on_it()
    {
        var (t, svc, lib, s1, s2, _) = Setup();
        var el1008 = lib.Hardware.Single(h => h.Id == "beckhoff-el1008");
        el1008.Channels.RemoveAll(c => c.Id == "di8");

        var item = Assert.Single(svc.Compare(lib));
        Assert.Equal(DefKind.Hardware, item.Kind);
        Assert.Equal(item.Effects.Freed.Single().DeviceId, s2.Id);
        svc.Apply([item]);
        Assert.NotNull(t.Assign.Find(s1.Id, "out"));
        Assert.Null(t.Assign.Find(s2.Id, "out"));
        Assert.Equal(7, t.Ps.HardwareDef("beckhoff-el1008")!.Channels.Count);
    }

    [Fact]
    public void Shared_channel_made_exclusive_keeps_only_the_first_assignment()
    {
        var t = new TestData();
        var svc = new LibraryUpdateService(t.Ps, t.Assign);
        var dev = new DeviceDefinition { Id = "ecat-dev", PartNumber = "ECAT", Connections = [new() { Id = "ecat", Name = "EtherCAT IN", Type = InterfaceTypes.EtherCAT }] };
        var port = new HardwareDefinition { Id = "ecat-port", PartNumber = "EK1100", Channels = [new() { Id = "x2", Label = "X2", Type = InterfaceTypes.EtherCAT, Shared = true }] };
        var g = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(g, dev, "A");
        var b = t.Ps.AddDevice(g, dev, "B");
        var hw = t.Ps.AddHardware(port, t.MainCabinet);
        t.Assign.AssignToChannel(a, "ecat", hw, "x2");
        t.Assign.AssignToChannel(b, "ecat", hw, "x2");

        var lib = new LibraryFile { Devices = [YamlFiles.Clone(dev)], Hardware = [YamlFiles.Clone(port)] };
        lib.Hardware[0].Channels[0].Shared = false;

        var item = Assert.Single(svc.Compare(lib));
        Assert.Equal(b.Id, item.Effects.Freed.Single().DeviceId);
        svc.Apply([item]);
        Assert.NotNull(t.Assign.Find(a.Id, "ecat"));
        Assert.Null(t.Assign.Find(b.Id, "ecat"));
    }

    [Fact]
    public void Definition_missing_from_library_defaults_to_skip_and_can_be_added()
    {
        var (t, svc, lib, _, _, _) = Setup();
        lib.Devices.RemoveAll(d => d.Id == Prox);

        var item = Assert.Single(svc.Compare(lib));
        Assert.False(item.InLibrary);
        Assert.Equal(DefUpdateAction.Skip, item.Action);
        Assert.DoesNotContain(item.Options, o => o.Action == DefUpdateAction.UpdateProject);
        item.Action = DefUpdateAction.UpdateProject;           // not offered: ignored
        Assert.Equal(DefUpdateAction.Skip, item.Action);

        item.Action = DefUpdateAction.SaveToLibrary;
        Assert.Equal(1, LibraryUpdateService.SaveToLibrary(lib, [item]));
        Assert.Contains(lib.Devices, d => d.Id == Prox);
        Assert.Empty(svc.Compare(lib));
        Assert.Equal(0, svc.Apply([item]).Updated);             // Apply only does UpdateProject rows
        Assert.Equal(3, t.Project.Assignments.Count);
    }

    [Fact]
    public void Save_to_library_overwrites_the_library_copy_and_leaves_the_project_alone()
    {
        var (t, svc, lib, _, _, _) = Setup();
        LibDev(lib, Prox).Description = "Edited in the library";

        var item = Assert.Single(svc.Compare(lib));
        item.Action = DefUpdateAction.SaveToLibrary;
        LibraryUpdateService.SaveToLibrary(lib, [item]);
        Assert.Equal(TestData.Dev(Prox).Description, LibDev(lib, Prox).Description);
        Assert.Equal(TestData.Dev(Prox).Description, t.Ps.DeviceDef(Prox)!.Description);
    }

    [Fact]
    public void Diff_marks_only_the_changed_parts()
    {
        var (_, svc, lib, _, _, _) = Setup();
        LibDev(lib, Prox).Description = "New description";
        LibDev(lib, Prox).Connections.RemoveAll(c => c.Id == "common");

        var item = Assert.Single(svc.Compare(lib));
        var rows = LibraryUpdateService.Diff(item.ProjectDef, item.LibraryDef);
        var different = rows.Where(r => r.IsDifferent).Select(r => r.Key).ToList();
        Assert.Contains("description", different);
        Assert.Contains("item:common", different);
        Assert.Contains("order", different);
        Assert.DoesNotContain("item:out", different);
        Assert.Equal("(none)", rows.Single(r => r.Key == "item:common").RemoteText);
    }

    [Fact]
    public void Unused_definition_after_delete_can_be_removed_so_re_adding_takes_a_fresh_copy()
    {
        var (t, svc, lib, s1, s2, hw) = Setup();
        t.Ps.AddDevice(t.Ps.FindParent(s1), TestData.Dev(Valve), "Valve");

        t.Ps.DeleteNode(s1);
        Assert.Empty(t.Ps.UnusedDefinitions([Prox], []));       // Sensor 2 still uses it
        t.Ps.DeleteNode(s2);
        var unused = Assert.Single(t.Ps.UnusedDefinitions([Prox, Valve], []));
        Assert.Equal(Prox, unused.Id);

        t.Ps.DeleteHardware(hw);
        Assert.Single(t.Ps.UnusedDefinitions([], ["beckhoff-el1008"]));

        // The "NC4+" case: the library entry changed while the project held an old copy.
        LibDev(lib, Prox).Notes = "Updated in the library";
        t.Ps.RemoveDefinition(unused);
        Assert.Null(t.Ps.DeviceDef(Prox));
        t.Ps.AddDevice(null, LibDev(lib, Prox), "Sensor 3");
        Assert.Equal("Updated in the library", t.Ps.DeviceDef(Prox)!.Notes);
        Assert.False(svc.DiffersFromLibrary(t.Ps.DeviceDef(Prox)!, lib));
    }
}
