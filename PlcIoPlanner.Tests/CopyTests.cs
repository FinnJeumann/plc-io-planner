using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

public class CopyTests
{
    private const string Prox = "panasonic-gx-h8a-p";
    private const string ProxNpn = "generic-prox-npn";
    private const string Valve = "generic-solenoid-24v";

    private static readonly NameMap LeftToRight = new("Left", "Right");

    /// <summary>Machine / Left Station / { Left Clamp Sensor, Left Clamp Valve, Gripper / Left Grip Sensor }.</summary>
    private static (TestData t, CopyService copy, Node left) Setup()
    {
        var t = new TestData();
        var copy = new CopyService(t.Ps, t.Assign);
        var machine = t.Ps.AddGroup(null, "Machine");
        machine.CabinetId = t.MainCabinet;
        var left = t.Ps.AddGroup(machine, "Left Station");
        t.Ps.AddDevice(left, TestData.Dev(Prox), "Left Clamp Sensor");
        t.Ps.AddDevice(left, TestData.Dev(Valve), "Left Clamp Valve");
        var gripper = t.Ps.AddGroup(left, "Gripper");
        t.Ps.AddDevice(gripper, TestData.Dev(Prox), "Left Grip Sensor");
        return (t, copy, left);
    }

    private static Node Child(Node parent, string name) => parent.Children.Single(c => c.Name == name);

    private static List<CopyChange> PlanAndApply(CopyService copy, Node source, Node target, NameMap map, Action<List<CopyChange>>? adjust = null)
    {
        var targets = new[] { (target, map) };
        var plan = copy.Plan(source, targets);
        adjust?.Invoke(plan);
        copy.Apply(source, targets, plan);
        return plan;
    }

    [Fact]
    public void Duplicating_a_group_gives_an_independent_unassigned_copy_with_renamed_items()
    {
        var (t, copy, left) = Setup();
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(Child(left, "Left Clamp Sensor"), "out", hw, "di1");
        left.Reviewed = true;

        var right = copy.Duplicate(left, LeftToRight);

        var siblings = t.Ps.SiblingsOf(left);
        Assert.Equal(siblings.IndexOf(left) + 1, siblings.IndexOf(right));
        Assert.Equal("Right Station", right.Name);
        Assert.False(right.Reviewed);
        Assert.Equal(["Right Clamp Sensor", "Right Clamp Valve", "Gripper"], right.Children.Select(c => c.Name));
        Assert.Equal("Right Grip Sensor", Child(right, "Gripper").Children[0].Name);

        var originals = ProjectService.Subtree(left).ToList();
        var copies = ProjectService.Subtree(right).ToList();
        Assert.Empty(copies.Select(c => c.Id).Intersect(originals.Select(o => o.Id)));
        Assert.Equal(originals.Select(o => o.Id), copies.Select(c => c.CopiedFrom));          // lineage recorded
        Assert.Equal(originals.Select(o => o.DefinitionId), copies.Select(c => c.DefinitionId));
        Assert.Single(t.Project.Assignments);                                                    // the copy has none
        Assert.Equal(t.MainCabinet, t.Ps.EffectiveCabinetId(Child(right, "Right Clamp Sensor")));

        // Copies of copies stay in the original's family.
        var far = copy.Duplicate(right, new NameMap("Right", "Far"));
        Assert.Equal(left.Id, far.CopiedFrom);
        Assert.Equal("Far Station", far.Name);
    }

    [Fact]
    public void Duplicate_names_get_copy_suffix_when_unchanged_and_a_single_device_is_a_plain_new_device()
    {
        var (_, copy, left) = Setup();
        Assert.Equal("Left Station (copy)", copy.Duplicate(left, NameMap.None).Name);

        var sensor = Child(left, "Left Clamp Sensor");
        var dup = copy.Duplicate(sensor, NameMap.None, "Left Clamp Sensor 2");
        Assert.Equal("Left Clamp Sensor 2", dup.Name);
        Assert.Null(dup.CopiedFrom);
        Assert.Equal(left.Children.IndexOf(sensor) + 1, left.Children.IndexOf(dup));
    }

    [Fact]
    public void Copy_to_adds_new_items_unassigned_and_keeps_the_targets_assignments_and_extras()
    {
        var (t, copy, left) = Setup();
        var right = copy.Duplicate(left, LeftToRight);
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        var rightSensor = Child(right, "Right Clamp Sensor");
        t.Assign.AssignToChannel(rightSensor, "out", hw, "di1");
        var door = t.Ps.AddDevice(right, TestData.Dev(Prox), "Right Door Switch");    // only the right side has a door

        t.Ps.AddDevice(left, TestData.Dev(Prox), "Left Unclamp Sensor");
        var plan = PlanAndApply(copy, left, right, LeftToRight);

        var add = Assert.Single(plan, c => c.Kind == CopyChangeKind.Add);
        Assert.Equal("Right Unclamp Sensor", add.ItemText);
        var keep = Assert.Single(plan, c => c.Kind == CopyChangeKind.OnlyInTarget);
        Assert.Same(door, keep.Target);
        Assert.False(keep.Apply);
        Assert.Equal(2, plan.Count);

        Assert.Contains(right.Children, c => c.Name == "Right Unclamp Sensor");
        Assert.Contains(door, right.Children);
        Assert.NotNull(t.Assign.Find(rightSensor.Id, "out"));
        Assert.Single(t.Project.Assignments);
        // Source order is followed; the extra stays after its old neighbour.
        Assert.Equal(["Right Clamp Sensor", "Right Clamp Valve", "Gripper", "Right Door Switch", "Right Unclamp Sensor"],
                     right.Children.Select(c => c.Name));

        // Nothing left to do afterwards.
        Assert.All(copy.Plan(left, [(right, LeftToRight)]), c => Assert.Equal(CopyChangeKind.OnlyInTarget, c.Kind));
    }

    [Fact]
    public void Copy_to_in_the_other_direction_adds_the_targets_new_item_to_the_original()
    {
        var (t, copy, left) = Setup();
        var right = copy.Duplicate(left, LeftToRight);
        t.Ps.AddDevice(right, TestData.Dev(Prox), "Right Door Switch");

        var plan = PlanAndApply(copy, right, left, new NameMap("Right", "Left"));
        Assert.Equal(CopyChangeKind.Add, Assert.Single(plan).Kind);
        Assert.Contains(left.Children, c => c.Name == "Left Door Switch");

        // Both now hold the door switch in the same family: no differences either way.
        Assert.Empty(copy.Plan(left, [(right, LeftToRight)]));
        Assert.Empty(copy.Plan(right, [(left, new NameMap("Right", "Left"))]));
    }

    [Fact]
    public void Items_deleted_in_the_source_are_removed_by_default_and_free_their_channels()
    {
        var (t, copy, left) = Setup();
        var right = copy.Duplicate(left, LeftToRight);
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        t.Assign.AssignToChannel(Child(right, "Right Clamp Sensor"), "out", hw, "di1");

        t.Ps.DeleteNode(Child(left, "Left Clamp Sensor"));
        var plan = PlanAndApply(copy, left, right, LeftToRight);

        var row = Assert.Single(plan);
        Assert.Equal(CopyChangeKind.DeletedInSource, row.Kind);
        Assert.True(row.Apply);
        Assert.Contains("1 assignment(s) freed", row.Details);
        Assert.DoesNotContain(right.Children, c => c.Name == "Right Clamp Sensor");
        Assert.Empty(t.Project.Assignments);
    }

    [Fact]
    public void Deletion_is_recognised_when_all_copies_are_updated_together()
    {
        var (_, copy, left) = Setup();
        var right = copy.Duplicate(left, LeftToRight);
        var middle = copy.Duplicate(left, new NameMap("Left", "Middle"));
        left.Children.Remove(Child(left, "Left Clamp Valve"));

        var targets = new[] { (right, LeftToRight), (middle, new NameMap("Left", "Middle")) };
        var plan = copy.Plan(left, targets);
        Assert.Equal(2, plan.Count);
        Assert.All(plan, c => { Assert.Equal(CopyChangeKind.DeletedInSource, c.Kind); Assert.True(c.Apply); });
        copy.Apply(left, targets, plan);
        Assert.DoesNotContain(right.Children, c => c.Name.Contains("Valve"));
        Assert.DoesNotContain(middle.Children, c => c.Name.Contains("Valve"));
    }

    [Fact]
    public void Changing_a_definition_in_the_source_keeps_assignments_that_still_fit()
    {
        var (t, copy, left) = Setup();
        var right = copy.Duplicate(left, LeftToRight);
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        var rightSensor = Child(right, "Right Clamp Sensor");
        t.Assign.AssignToChannel(rightSensor, "out", hw, "di1");
        t.Assign.AssignToSupplyBus(rightSensor, "supply", t.Project.SupplyBuses[0]);

        // Left's sensor becomes an NPN prox: its output no longer fits a PNP input, its +24V still fits the bus.
        t.Ps.EnsureDefinition(TestData.Dev(ProxNpn));
        Child(left, "Left Clamp Sensor").DefinitionId = ProxNpn;
        var plan = PlanAndApply(copy, left, right, LeftToRight);

        var row = Assert.Single(plan);
        Assert.Equal(CopyChangeKind.ChangeDefinition, row.Kind);
        Assert.Contains("1 assignment(s) freed", row.Details);
        Assert.Equal(ProxNpn, rightSensor.DefinitionId);
        Assert.Null(t.Assign.Find(rightSensor.Id, "out"));
        Assert.NotNull(t.Assign.Find(rightSensor.Id, "supply"));
    }

    [Fact]
    public void An_item_moved_in_the_source_is_moved_in_the_target_with_its_assignments()
    {
        var (t, copy, left) = Setup();
        var right = copy.Duplicate(left, LeftToRight);
        var hw = t.Ps.AddHardware(TestData.Hw("beckhoff-el1008"), t.MainCabinet);
        var rightValve = Child(right, "Right Clamp Valve");
        var rightSensor = Child(right, "Right Clamp Sensor");
        t.Assign.AssignToChannel(rightSensor, "out", hw, "di1");

        // Left: the clamp sensor moves into a new "Clamp" group (the group itself is new), the valve into Gripper.
        var clamp = t.Ps.AddGroup(left, "Clamp");
        t.Ps.MoveNode(Child(left, "Left Clamp Sensor"), clamp);
        t.Ps.MoveNode(Child(left, "Left Clamp Valve"), Child(left, "Gripper"));

        var plan = PlanAndApply(copy, left, right, LeftToRight);

        Assert.Equal(2, plan.Count(c => c.Kind == CopyChangeKind.Move));
        Assert.Single(plan, c => c.Kind == CopyChangeKind.Add);   // the new Clamp group, holding the moved sensor
        Assert.DoesNotContain(plan, c => c.Kind is CopyChangeKind.DeletedInSource or CopyChangeKind.OnlyInTarget);
        Assert.Contains(rightValve, Child(right, "Gripper").Children);
        Assert.Contains(rightSensor, Child(right, "Clamp").Children);
        Assert.NotNull(t.Assign.Find(rightSensor.Id, "out"));
        Assert.Single(ProjectService.Subtree(right), n => n.DefinitionId == Prox && n.Name.Contains("Clamp"));
    }

    [Fact]
    public void Hand_built_groups_match_by_name_and_remember_it()
    {
        var (t, copy, left) = Setup();
        var right = t.Ps.AddGroup(t.Ps.FindParent(left), "Right Station");
        var sensor = t.Ps.AddDevice(right, TestData.Dev(Prox), "Right Clamp Sensor");

        var plan = copy.Plan(left, [(right, LeftToRight)]);
        Assert.DoesNotContain(plan, c => c.Target == sensor);                  // matched by name
        Assert.Equal(2, plan.Count(c => c.Kind == CopyChangeKind.Add));        // valve + gripper group
        copy.Apply(left, [(right, LeftToRight)], plan);

        Assert.Equal(Child(left, "Left Clamp Sensor").Id, sensor.CopiedFrom); // lineage recorded for next time
        sensor.Name = "Clamped?";                                              // renaming no longer breaks the match
        Assert.Empty(copy.Plan(left, [(right, LeftToRight)]));
    }

    [Fact]
    public void Targets_inside_or_around_the_source_are_refused()
    {
        var (t, _, left) = Setup();
        var gripper = Child(left, "Gripper");
        var machine = t.Ps.FindParent(left)!;
        Assert.NotNull(CopyService.WhyCantCopyTo(left, left));
        Assert.NotNull(CopyService.WhyCantCopyTo(left, gripper));
        Assert.NotNull(CopyService.WhyCantCopyTo(left, machine));
        Assert.NotNull(CopyService.WhyCantCopyTo(left, Child(left, "Left Clamp Sensor")));
        var other = t.Ps.AddGroup(machine, "Other");
        var inner = t.Ps.AddGroup(other, "Inner");
        Assert.Null(CopyService.WhyCantCopyTo(left, other));
        Assert.NotNull(CopyService.WhyCantCopyTo(left, [other, inner]));
    }

    [Theory]
    [InlineData("Left Station", "Right Station", "Left", "Right")]
    [InlineData("Station L", "Station R", "L", "R")]
    [InlineData("Infeed Left Gripper", "Infeed Right Gripper", "Left", "Right")]
    [InlineData("Same", "Same", "", "")]
    [InlineData("Left", "Left Copy", "", "")]
    [InlineData("Left Station", "Gripper", "", "")]
    public void Find_replace_is_suggested_from_the_two_group_names(string from, string to, string find, string replace)
    {
        var m = NameMap.Suggest(from, to);
        Assert.Equal(find, m.Find);
        Assert.Equal(replace, m.Replace);
    }
}
