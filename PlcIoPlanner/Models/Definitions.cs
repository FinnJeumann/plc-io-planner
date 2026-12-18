using YamlDotNet.Serialization;

namespace PlcIoPlanner.Models;

// Definitions are reusable "catalog" entries. They live in a library (.iolib.yaml),
// and a copy of each one a project uses is embedded in the project file.
// They are plain data: no change notification needed, the UI does not edit them in place.

/// <summary>A field device type, e.g. "Panasonic GX-H8A-P" or "Beckhoff AM8033".</summary>
public class DeviceDefinition
{
    public string Id { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Notes { get; set; }
    public List<ConnectionDefinition> Connections { get; set; } = [];

    [YamlIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Manufacturer) ? PartNumber : $"{Manufacturer} {PartNumber}";
}

/// <summary>One thing a device needs connected: a signal, an interface, or a power point.</summary>
public class ConnectionDefinition
{
    /// <summary>Unique within its device definition. Assignments refer to it, so don't change it once used.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = [];
    /// <summary>Only meaningful on Supply connections.</summary>
    [YamlMember(Alias = "currentDraw_mA")]
    public double? CurrentDraw_mA { get; set; }
}

/// <summary>A PLC-side part: an EL/EK terminal, a drive, a potential distribution terminal, ...</summary>
public class HardwareDefinition
{
    public string Id { get; set; } = "";
    public string Manufacturer { get; set; } = "Beckhoff";
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Notes { get; set; }
    public List<ChannelDefinition> Channels { get; set; } = [];

    [YamlIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Description) ? PartNumber : $"{PartNumber} ({Description})";
}

/// <summary>One resource on a hardware part that a device connection can be linked to.</summary>
public class ChannelDefinition
{
    /// <summary>Unique within its hardware definition.</summary>
    public string Id { get; set; } = "";
    /// <summary>Label shown to the user, e.g. "1" or "A".</summary>
    public string Label { get; set; } = "";
    public string Type { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = [];
    /// <summary>Shared resources (a bus port, a CANopen master) can take many connections. Default: exclusive.</summary>
    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.OmitDefaults)]
    public bool Shared { get; set; }
}

/// <summary>Contents of a library file, and the "definitions" section of a project file.</summary>
public class DefinitionSet
{
    public List<DeviceDefinition> Devices { get; set; } = [];
    public List<HardwareDefinition> Hardware { get; set; } = [];
}
