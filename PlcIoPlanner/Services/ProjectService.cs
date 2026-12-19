using System.Collections.ObjectModel;
using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

/// <summary>
/// Edits to the machine tree, hardware list, cabinets and supply buses, plus lookups.
/// The window calls these; it never changes the Project's collections itself.
/// Anything that would remove assignments goes through here so they are cleaned up consistently.
/// </summary>
public class ProjectService(Project project)
{
    public Project Project { get; } = project;

    public static Project NewProject()
    {
        var p = new Project();
        var main = new Cabinet { Id = IdGenerator.New("cab"), Name = "Main Cabinet" };
        p.Cabinets.Add(main);
        p.SupplyBuses.Add(new SupplyBus { Id = IdGenerator.New("sb"), Name = "Main 24V", Voltage = "24V", CabinetId = main.Id });
        p.SupplyBuses.Add(new SupplyBus { Id = IdGenerator.New("sb"), Name = "Main 0V (24V system)", Voltage = "24V", CabinetId = main.Id });
        return p;
    }

    // ---------- Lookups ----------

    /// <summary>Every node in the tree, depth first (parents before children).</summary>
    public IEnumerable<Node> AllNodes() => Walk(Project.Tree);

    public IEnumerable<Node> AllDevices() => AllNodes().Where(n => n.IsDevice);

    /// <summary>A node and everything below it, depth first.</summary>
    public static IEnumerable<Node> Subtree(Node node) => Walk([node]);

    private static IEnumerable<Node> Walk(IEnumerable<Node> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in Walk(n.Children)) yield return c;
        }
    }

    public Node? FindNode(string id) => AllNodes().FirstOrDefault(n => n.Id == id);

    /// <summary>The collection a node lives in (its parent's Children, or the top level).</summary>
    public ObservableCollection<Node> SiblingsOf(Node node) =>
        FindParent(node)?.Children ?? Project.Tree;

    public Node? FindParent(Node node) =>
        AllNodes().FirstOrDefault(n => n.Children.Contains(node));

    /// <summary>Path from the top of the tree down to (and including) the node.</summary>
    public List<Node> PathTo(Node node)
    {
        var path = new List<Node>();
        for (var n = node; n != null; n = FindParent(n)) path.Insert(0, n);
        return path;
    }

    public string PathText(Node node) => string.Join(" / ", PathTo(node).Select(n => n.Name));

    public DeviceDefinition? DeviceDef(string? id) => Project.Definitions.Devices.FirstOrDefault(d => d.Id == id);
    public HardwareDefinition? HardwareDef(string? id) => Project.Definitions.Hardware.FirstOrDefault(d => d.Id == id);
    public HardwareInstance? FindHardware(string? id) => Project.Hardware.FirstOrDefault(h => h.Id == id);
    public Cabinet? FindCabinet(string? id) => Project.Cabinets.FirstOrDefault(c => c.Id == id);
    public SupplyBus? FindSupplyBus(string? id) => Project.SupplyBuses.FirstOrDefault(b => b.Id == id);

    /// <summary>
    /// The cabinet a device is wired to: its own setting, else the nearest parent group's default.
    /// Null if nothing in the chain sets one.
    /// </summary>
    public string? EffectiveCabinetId(Node node)
    {
        var path = PathTo(node);
        for (var i = path.Count - 1; i >= 0; i--)
            if (path[i].CabinetId != null) return path[i].CabinetId;
        return null;
    }

    public string CabinetName(string? id) => FindCabinet(id)?.Name ?? "(no cabinet)";

    // ---------- Tree edits ----------

    public Node AddGroup(Node? parent, string name)
    {
        var node = new Node { Id = IdGenerator.New("n"), Name = name, Kind = NodeKind.Group };
        (parent?.Children ?? Project.Tree).Add(node);
        return node;
    }

    /// <summary>
    /// Places a device from the library. A copy of the definition is embedded in the project
    /// (if it isn't already), so later library edits don't silently change this project.
    /// </summary>
    public Node AddDevice(Node? parent, DeviceDefinition libraryDef, string name)
    {
        EnsureDefinition(libraryDef);
        var node = new Node { Id = IdGenerator.New("d"), Name = name, Kind = NodeKind.Device, DefinitionId = libraryDef.Id };
        (parent?.Children ?? Project.Tree).Add(node);
        return node;
    }

    public void EnsureDefinition(DeviceDefinition libraryDef)
    {
        if (DeviceDef(libraryDef.Id) == null)
            Project.Definitions.Devices.Add(YamlFiles.Clone(libraryDef));
    }

    public void EnsureDefinition(HardwareDefinition libraryDef)
    {
        if (HardwareDef(libraryDef.Id) == null)
            Project.Definitions.Hardware.Add(YamlFiles.Clone(libraryDef));
    }

    /// <summary>
    /// Of the given definition ids, the embedded definitions nothing in the project uses any more
    /// (asked about after a delete, so re-adding the part later takes a fresh copy from the library).
    /// </summary>
    public List<IDefinition> UnusedDefinitions(IEnumerable<string> deviceDefIds, IEnumerable<string> hardwareDefIds)
    {
        var usedDevices = AllDevices().Select(n => n.DefinitionId).ToHashSet();
        var usedHardware = Project.Hardware.Select(h => h.DefinitionId).ToHashSet();
        var devIds = deviceDefIds.ToHashSet();
        var hwIds = hardwareDefIds.ToHashSet();
        return Project.Definitions.Devices.Where(d => devIds.Contains(d.Id) && !usedDevices.Contains(d.Id)).Cast<IDefinition>()
            .Concat(Project.Definitions.Hardware.Where(h => hwIds.Contains(h.Id) && !usedHardware.Contains(h.Id)))
            .ToList();
    }

    /// <summary>Removes an embedded definition. Only call for one nothing uses (see UnusedDefinitions).</summary>
    public void RemoveDefinition(IDefinition def)
    {
        if (def is DeviceDefinition d) Project.Definitions.Devices.Remove(d);
        else if (def is HardwareDefinition h) Project.Definitions.Hardware.Remove(h);
    }

    /// <summary>Removes a node and everything below it, and frees their channels. Returns the assignments removed.</summary>
    public List<Assignment> DeleteNode(Node node)
    {
        var deviceIds = Walk([node]).Where(n => n.IsDevice).Select(n => n.Id).ToHashSet();
        var removed = Project.Assignments.Where(a => deviceIds.Contains(a.DeviceId)).ToList();
        foreach (var a in removed) Project.Assignments.Remove(a);
        SiblingsOf(node).Remove(node);
        return removed;
    }

    public bool CanMove(Node node, Node? newParent)
    {
        if (newParent == null) return true;
        if (newParent.IsDevice) return false;
        // Can't move a node into itself or anything below it.
        return !Walk([node]).Contains(newParent);
    }

    /// <summary>Moves a node under a new parent (null = top level). IDs don't change, so links survive.</summary>
    public void MoveNode(Node node, Node? newParent, int index = -1)
    {
        if (!CanMove(node, newParent)) throw new InvalidOperationException("A node can't be moved into itself, below itself, or under a device.");
        SiblingsOf(node).Remove(node);
        var target = newParent?.Children ?? Project.Tree;
        if (index < 0 || index > target.Count) target.Add(node); else target.Insert(index, node);
    }

    /// <summary>Moves a node so it sits right after another node, in that node's parent (used by drag-and-drop onto a device).</summary>
    public void MoveNodeAfter(Node node, Node target)
    {
        if (node == target) return;
        var newParent = FindParent(target);
        if (!CanMove(node, newParent)) throw new InvalidOperationException("A node can't be moved into itself or below itself.");
        SiblingsOf(node).Remove(node);
        var list = newParent?.Children ?? Project.Tree;
        list.Insert(list.IndexOf(target) + 1, node);
    }

    /// <summary>Moves a node up (-1) or down (+1) among its siblings.</summary>
    public void Reorder(Node node, int delta)
    {
        var list = SiblingsOf(node);
        var i = list.IndexOf(node);
        var j = i + delta;
        if (j >= 0 && j < list.Count) list.Move(i, j);
    }

    // ---------- Hardware ----------

    public HardwareInstance AddHardware(HardwareDefinition libraryDef, string? cabinetId)
    {
        EnsureDefinition(libraryDef);
        var n = Project.Hardware.Count(h => HardwareDef(h.DefinitionId)?.PartNumber == libraryDef.PartNumber) + 1;
        string designation;
        do designation = $"{libraryDef.PartNumber}({n++})";
        while (Project.Hardware.Any(h => h.Designation == designation));

        var hw = new HardwareInstance { Id = IdGenerator.New("hw"), DefinitionId = libraryDef.Id, CabinetId = cabinetId, Designation = designation };
        Project.Hardware.Add(hw);
        return hw;
    }

    /// <summary>Removes a hardware part. Connections that were on it become unassigned. Returns the assignments removed.</summary>
    public List<Assignment> DeleteHardware(HardwareInstance hw)
    {
        var removed = Project.Assignments.Where(a => a.HardwareId == hw.Id).ToList();
        foreach (var a in removed) Project.Assignments.Remove(a);
        Project.Hardware.Remove(hw);
        return removed;
    }

    /// <summary>Moves hardware up/down within its cabinet (this is the E-bus order). Assignments are untouched.</summary>
    public void ReorderHardware(HardwareInstance hw, int delta)
    {
        var sameCabinet = Project.Hardware.Where(h => h.CabinetId == hw.CabinetId).ToList();
        var i = sameCabinet.IndexOf(hw);
        var j = i + delta;
        if (j < 0 || j >= sameCabinet.Count) return;
        var other = sameCabinet[j];
        Project.Hardware.Move(Project.Hardware.IndexOf(hw), Project.Hardware.IndexOf(other));
    }

    public IEnumerable<HardwareInstance> HardwareIn(string? cabinetId) =>
        Project.Hardware.Where(h => h.CabinetId == cabinetId);

    // ---------- Cabinets & supply buses ----------

    public Cabinet AddCabinet(string name)
    {
        var c = new Cabinet { Id = IdGenerator.New("cab"), Name = name };
        Project.Cabinets.Add(c);
        return c;
    }

    public SupplyBus AddSupplyBus(string name, string voltage, string? cabinetId)
    {
        var b = new SupplyBus { Id = IdGenerator.New("sb"), Name = name, Voltage = voltage, CabinetId = cabinetId };
        Project.SupplyBuses.Add(b);
        return b;
    }

    /// <summary>Removes a supply bus. Connections tied to it become unsupplied. Returns the assignments removed.</summary>
    public List<Assignment> DeleteSupplyBus(SupplyBus bus)
    {
        var removed = Project.Assignments.Where(a => a.SupplyBusId == bus.Id).ToList();
        foreach (var a in removed) Project.Assignments.Remove(a);
        Project.SupplyBuses.Remove(bus);
        return removed;
    }

    /// <summary>A cabinet can only be deleted when nothing refers to it.</summary>
    public string? WhyCantDeleteCabinet(Cabinet cab)
    {
        if (Project.Hardware.Any(h => h.CabinetId == cab.Id)) return "it still contains hardware";
        if (Project.SupplyBuses.Any(b => b.CabinetId == cab.Id)) return "it still has supply buses";
        if (AllNodes().Any(n => n.CabinetId == cab.Id)) return "tree nodes still refer to it";
        return null;
    }

    public void DeleteCabinet(Cabinet cab)
    {
        var why = WhyCantDeleteCabinet(cab);
        if (why != null) throw new InvalidOperationException($"Can't delete cabinet '{cab.Name}': {why}.");
        Project.Cabinets.Remove(cab);
    }
}
