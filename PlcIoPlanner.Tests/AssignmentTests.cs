using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

public class AssignmentTests
{
    [Fact]
    public void Counts_are_derived_from_devices_without_manual_totals()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var prox = TestData.Dev("panasonic-gx-h8a-p");
        t.Ps.AddDevice(axis, prox, "Home 1");
        t.Ps.AddDevice(axis, prox, "Home 2");
        t.Ps.AddHardware(TestData.Hw("beckhoff-el1809"), t.MainCabinet);

        var di = t.Analysis.Counts().Single(r => r.Type == InterfaceTypes.DigitalInput);
        Assert.Equal(2, di.Required);
        Assert.Equal(0, di.Assigned);
        Assert.Equal(16, di.FreeChannels);
        Assert.Equal("Home 1, Home 2", di.Devices);
    }

    [Fact]
    public void Two_identical_terminals_have_distinct_channels()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var b = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "B");
        var hw1 = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        var hw2 = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        Assert.Equal("EL1008(1)", hw1.Designation);
        Assert.Equal("EL1008(2)", hw2.Designation);

        t.Assign.AssignToChannel(a, "out", hw1, "di1");
        t.Assign.AssignToChannel(b, "out", hw2, "di1");   // same channel id, different instance: fine
        Assert.Equal(2, t.Project.Assignments.Count);
    }

    [Fact]
    public void Exclusive_channel_cannot_be_assigned_twice()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var b = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "B");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);

        t.Assign.AssignToChannel(a, "out", hw, "di1");
        var ex = Assert.Throws<InvalidOperationException>(() => t.Assign.AssignToChannel(b, "out", hw, "di1"));
        Assert.Contains("already used by A", ex.Message);
        Assert.DoesNotContain(t.Assign.Targets(b, "out"), x => x.Hardware == hw && x.Channel!.Id == "di1");
    }

    [Fact]
    public void Servo_cannot_be_assigned_to_stepper_terminal()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var motor = t.Ps.AddDevice(axis, TestData.Dev("beckhoff-am8033-oct"), "Y Motor");
        var stepper = t.Ps.AddHardware(TestData.Hw("beckhoff-el7062"), t.MainCabinet);
        var servo = t.Ps.AddHardware(TestData.Hw("beckhoff-el7221-9014"), t.MainCabinet);

        Assert.Throws<InvalidOperationException>(() => t.Assign.AssignToChannel(motor, "motor", stepper, "m1"));
        var targets = t.Assign.Targets(motor, "motor");
        Assert.All(targets, x => Assert.Equal(servo, x.Hardware));
        t.Assign.AssignToChannel(motor, "motor", servo, "m1");
    }

    [Fact]
    public void Reassigning_moves_the_connection_and_frees_old_channel()
    {
        var t = new TestData();
        var a = t.Ps.AddDevice(t.ThreeLevelGroup(), TestData.Dev("panasonic-gx-h8a-p"), "A");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");
        t.Assign.AssignToChannel(a, "out", hw, "di2");
        Assert.Single(t.Project.Assignments);
        Assert.Empty(t.Assign.OnChannel(hw.Id, "di1"));
    }

    [Fact]
    public void Deleting_a_device_frees_its_channels_and_leaves_others_alone()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var b = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "B");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");
        t.Assign.AssignToChannel(b, "out", hw, "di2");

        var removed = t.Ps.DeleteNode(a);

        Assert.Single(removed);
        Assert.Empty(t.Assign.OnChannel(hw.Id, "di1"));
        Assert.Single(t.Assign.OnChannel(hw.Id, "di2"));
        Assert.Equal(b.Id, t.Project.Assignments.Single().DeviceId);
    }

    [Fact]
    public void Deleting_a_group_frees_all_descendant_devices()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");

        t.Ps.DeleteNode(t.Project.Tree[0]);

        Assert.Empty(t.Project.Assignments);
        Assert.Empty(t.Ps.AllNodes());
    }

    [Fact]
    public void Adding_a_device_does_not_disturb_existing_assignments()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");

        var b = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "B");

        Assert.Single(t.Project.Assignments);
        Assert.Equal(ConnStatus.Unassigned, t.Analysis.ConnectionRows(b).Single(r => r.Connection.Id == "out").Status);
    }

    [Fact]
    public void Rename_and_move_keep_links_and_cabinet_inheritance_applies()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, TestData.Dev("panasonic-gx-h8a-p"), "A");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");

        var uff = t.Ps.AddCabinet("UFF");
        var other = t.Ps.AddGroup(null, "Other area");
        other.CabinetId = uff.Id;

        a.Name = "Renamed";
        t.Ps.MoveNode(a, other);

        Assert.Equal(a.Id, t.Project.Assignments.Single().DeviceId);
        Assert.Equal(uff.Id, t.Ps.EffectiveCabinetId(a));
        Assert.True(t.Analysis.ConnectionRows(a).Single(r => r.Connection.Id == "out").CrossCabinet);
    }

    [Fact]
    public void Cannot_move_group_into_its_own_descendant()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        Assert.Throws<InvalidOperationException>(() => t.Ps.MoveNode(t.Project.Tree[0], axis));
    }

    [Fact]
    public void Deleting_hardware_makes_its_connections_unassigned_again()
    {
        var t = new TestData();
        var a = t.Ps.AddDevice(t.ThreeLevelGroup(), TestData.Dev("panasonic-gx-h8a-p"), "A");
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(a, "out", hw, "di1");

        t.Ps.DeleteHardware(hw);

        Assert.Equal(ConnStatus.Unassigned, t.Analysis.ConnectionRows(a).Single(r => r.Connection.Id == "out").Status);
    }

    [Fact]
    public void Power_connections_can_be_supplied_by_bus_or_terminal_point_and_bus_load_sums()
    {
        var t = new TestData();
        var def = YamlFiles.Clone(TestData.Dev("panasonic-gx-h8a-p"));
        def.Id = "prox-with-draw";
        def.Connections.Single(c => c.Id == "supply").CurrentDraw_mA = 20;
        var axis = t.ThreeLevelGroup();
        var a = t.Ps.AddDevice(axis, def, "A");
        var b = t.Ps.AddDevice(axis, def, "B");
        var bus24 = t.Project.SupplyBuses[0];
        var pd = t.Ps.AddHardware(TestData.Hw("beckhoff-el9184"), t.MainCabinet);

        t.Assign.AssignToSupplyBus(a, "supply", bus24);
        t.Assign.AssignToSupplyBus(b, "supply", bus24);
        t.Assign.AssignToChannel(a, "common", pd, "g1");

        Assert.Equal((40.0, 0), t.Analysis.BusLoad(bus24));
        var rowsB = t.Analysis.ConnectionRows(b);
        Assert.Equal(ConnStatus.Assigned, rowsB.Single(r => r.Connection.Id == "supply").Status);
        Assert.Equal(ConnStatus.Unsupplied, rowsB.Single(r => r.Connection.Id == "common").Status);

        var bus5 = t.Ps.AddSupplyBus("5V", "5V", t.MainCabinet);
        Assert.Throws<InvalidOperationException>(() => t.Assign.AssignToSupplyBus(a, "supply", bus5));
    }
}
