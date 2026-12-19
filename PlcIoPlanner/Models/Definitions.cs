using YamlDotNet.Serialization;

namespace PlcIoPlanner.Models;

// Definitions are reusable "catalog" entries. They live in a library (.iolib.yaml),
// and a copy of each one a project uses is embedded in the project file.
// They are plain data: no change notification. The library editor edits them through
// small row wrappers (Views/LibraryRows.cs).
//
// Every field added after the first version is optional, so older files still load.

/// <summary>A field device type, e.g. "Panasonic GX-H8A-P" or "Beckhoff AM8033".</summary>
public class DeviceDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Free text, e.g. "Sensor", "Valve", "Motor". Used for grouping and filtering.</summary>
    public string? Category { get; set; }
    /// <summary>What you order it by when that differs from the part number (distributor / full ordering code).</summary>
    public string? OrderCode { get; set; }
    /// <summary>URL or file path of the datasheet.</summary>
    public string? Datasheet { get; set; }
    /// <summary>Set when someone has checked the definition against the datasheet. Missing = unverified.</summary>
    public VerifiedInfo? Verified { get; set; }
    public string? Notes { get; set; }
    /// <summary>Physical connectors (M12, M23, ...). Connections point at them; flying-lead devices have none.</summary>
    public List<ConnectorDefinition> Connectors { get; set; } = [];
    public List<ConnectionDefinition> Connections { get; set; } = [];

    [YamlIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Manufacturer) ? PartNumber : $"{Manufacturer} {PartNumber}";
}

/// <summary>One thing a device needs connected: a signal, an interface, or a power point.</summary>
public class ConnectionDefinition : IPortDefinition
{
    /// <summary>Unique within its device definition. Assignments refer to it, so it never changes once created.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = [];
    /// <summary>Only meaningful on Supply connections.</summary>
    [YamlMember(Alias = "currentDraw_mA", ApplyNamingConventions = false)]
    public double? CurrentDraw_mA { get; set; }
    /// <summary>
    /// Older files: the app used to write this key as "currentDrawMA". Still read; never written
    /// (always null when saving, so it is left out).
    /// </summary>
    [YamlMember(Alias = "currentDrawMA", ApplyNamingConventions = false)]
    public double? LegacyCurrentDrawMA { get => null; set { if (value != null) CurrentDraw_mA ??= value; } }
    /// <summary>
    /// Power connections only: the id of another connection of this device that supplies it
    /// (e.g. +24V through the IO-Link port). It then counts as supplied once that connection is assigned.
    /// </summary>
    public string? SuppliedBy { get; set; }
    /// <summary>Id of the device connector this connection is on.</summary>
    public string? Connector { get; set; }
    /// <summary>Pin positions on the connector, e.g. "4" or "D,E". Information only.</summary>
    public string? Pins { get; set; }
    /// <summary>Wire colour/marker on flying leads or a cable, e.g. "BK". Information only.</summary>
    public string? Wire { get; set; }
    public string? Notes { get; set; }
}

/// <summary>A PLC-side part: an EL/EK terminal, a drive, a potential distribution terminal, ...</summary>
public class HardwareDefinition : IDefinition
{
    public string Id { get; set; } = "";
    public string Manufacturer { get; set; } = "Beckhoff";
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Free text, e.g. "Digital input", "Drive", "Power".</summary>
    public string? Category { get; set; }
    public string? OrderCode { get; set; }
    public string? Datasheet { get; set; }
    public VerifiedInfo? Verified { get; set; }
    public string? Notes { get; set; }
    /// <summary>Connectors on the part, e.g. "X13 feedback" on a drive. Terminals usually need none: use pins (terminal points).</summary>
    public List<ConnectorDefinition> Connectors { get; set; } = [];
    public List<ChannelDefinition> Channels { get; set; } = [];

    [YamlIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Description) ? PartNumber : $"{PartNumber} ({Description})";
}

/// <summary>One resource on a hardware part that a device connection can be linked to.</summary>
public class ChannelDefinition : IPortDefinition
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
    public string? Connector { get; set; }
    /// <summary>Terminal points or connector pins, e.g. "1" or "1,5". Information only.</summary>
    public string? Pins { get; set; }
    public string? Wire { get; set; }
    public string? Notes { get; set; }
}

/// <summary>A physical connector on a device or hardware part.</summary>
public class ConnectorDefinition
{
    /// <summary>Unique within its definition; connections/channels refer to it.</summary>
    public string Id { get; set; } = "";
    /// <summary>As marked on the part, e.g. "X1" or "X1 EtherCAT IN".</summary>
    public string Name { get; set; } = "";
    /// <summary>Free text, e.g. "M12 A-coded 5-pin".</summary>
    public string? Type { get; set; }
    public string? Notes { get; set; }
}

/// <summary>Who checked a definition against its datasheet, and when (yyyy-MM-dd).</summary>
public class VerifiedInfo
{
    public string By { get; set; } = "";
    public string Date { get; set; } = "";
}

/// <summary>What device and hardware definitions have in common (used by the library editor and sync).</summary>
public interface IDefinition
{
    string Id { get; set; }
    string Manufacturer { get; set; }
    string PartNumber { get; set; }
    string Description { get; set; }
    string? Category { get; set; }
    string? OrderCode { get; set; }
    string? Datasheet { get; set; }
    VerifiedInfo? Verified { get; set; }
    string? Notes { get; set; }
    List<ConnectorDefinition> Connectors { get; set; }
    string DisplayName { get; }
}

/// <summary>What connections and channels have in common.</summary>
public interface IPortDefinition
{
    string Id { get; set; }
    string Type { get; set; }
    Dictionary<string, string> Attributes { get; set; }
    string? Connector { get; set; }
    string? Pins { get; set; }
    string? Wire { get; set; }
    string? Notes { get; set; }
}

/// <summary>Contents of a library file, and the "definitions" section of a project file.</summary>
public class DefinitionSet
{
    public List<DeviceDefinition> Devices { get; set; } = [];
    public List<HardwareDefinition> Hardware { get; set; } = [];
}
