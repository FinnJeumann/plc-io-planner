using YamlDotNet.Serialization;
using System.Collections.ObjectModel;

namespace PlcIoPlanner.Models;

/// <summary>
/// One machine. This is exactly what gets saved to the .ioproj.yaml file.
/// Everything links by Id, never by name or position, so renaming/moving is always safe.
/// </summary>
public class Project : ModelBase
{
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public const int CurrentSchemaVersion = 1;

    private string _name = "New Machine";
    public string Name { get => _name; set => Set(ref _name, value); }

    public string? Notes { get; set; }

    public ObservableCollection<Cabinet> Cabinets { get; set; } = [];
    public ObservableCollection<SupplyBus> SupplyBuses { get; set; } = [];

    /// <summary>The machine tree: top-level groups (and possibly devices).</summary>
    public ObservableCollection<Node> Tree { get; set; } = [];

    /// <summary>Placed PLC hardware. Order within a cabinet = E-bus order.</summary>
    public ObservableCollection<HardwareInstance> Hardware { get; set; } = [];

    public ObservableCollection<Assignment> Assignments { get; set; } = [];

    /// <summary>Embedded copies of the library definitions this project uses.</summary>
    public DefinitionSet Definitions { get; set; } = new();
}

public class Cabinet : ModelBase
{
    public string Id { get; set; } = "";
    private string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }
}

/// <summary>A DC rail such as "Main 24V" that power connections can be tied to directly.</summary>
public class SupplyBus : ModelBase
{
    public string Id { get; set; } = "";
    private string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Voltage { get; set; } = "24V";
    public string? CabinetId { get; set; }
    /// <summary>Optional. Comparing load against capacity is a later feature.</summary>
    [YamlMember(Alias = "capacity_mA", ApplyNamingConventions = false)]
    public double? Capacity_mA { get; set; }
    /// <summary>Older files: the app used to write this key as "capacityMA". Still read; never written.</summary>
    [YamlMember(Alias = "capacityMA", ApplyNamingConventions = false)]
    public double? LegacyCapacityMA { get => null; set { if (value != null) Capacity_mA ??= value; } }
}

public enum NodeKind { Group, Device }

/// <summary>
/// A node in the machine tree. A Group organises (area, station, function) and has children.
/// A Device node is a placed device: it points at a DeviceDefinition and its Id is the device's identity.
/// </summary>
public class Node : ModelBase
{
    public string Id { get; set; } = "";

    private string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }

    public NodeKind Kind { get; set; } = NodeKind.Group;

    /// <summary>Device nodes only: which definition this device is.</summary>
    public string? DefinitionId { get; set; }

    /// <summary>
    /// Groups: default cabinet for everything below. Devices: cabinet override.
    /// Null = inherit from the nearest parent group that sets one.
    /// </summary>
    private string? _cabinetId;
    public string? CabinetId { get => _cabinetId; set => Set(ref _cabinetId, value); }

    private bool _reviewed;
    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.OmitDefaults)]
    public bool Reviewed { get => _reviewed; set => Set(ref _reviewed, value); }

    public string? Notes { get; set; }

    /// <summary>Set by Duplicate: the node this one was copied from. Used later by "Copy to...".</summary>
    public string? CopiedFrom { get; set; }

    public ObservableCollection<Node> Children { get; set; } = [];

    [YamlIgnore] public bool IsDevice => Kind == NodeKind.Device;

    // UI state only (not saved): lets code expand/select a node in the TreeView.
    private bool _isExpanded = true;
    [YamlIgnore] public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    private bool _isSelected;
    [YamlIgnore] public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>UI only: part number shown next to device names in the tree. Filled in by the window.</summary>
    private string _subtitle = "";
    [YamlIgnore] public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
}

/// <summary>A placed PLC hardware part, e.g. "EL1809(1)" in the Main cabinet.</summary>
public class HardwareInstance : ModelBase
{
    public string Id { get; set; } = "";
    private string _designation = "";
    public string Designation { get => _designation; set => Set(ref _designation, value); }
    public string DefinitionId { get; set; } = "";
    public string? CabinetId { get; set; }
    public string? Notes { get; set; }
}

/// <summary>
/// Links one device connection to exactly one target: a hardware channel, or a supply bus (power connections only).
/// </summary>
public class Assignment
{
    public string DeviceId { get; set; } = "";
    public string ConnectionId { get; set; } = "";

    public string? HardwareId { get; set; }
    public string? ChannelId { get; set; }

    public string? SupplyBusId { get; set; }

    [YamlIgnore] public bool IsChannel => HardwareId != null;
}
