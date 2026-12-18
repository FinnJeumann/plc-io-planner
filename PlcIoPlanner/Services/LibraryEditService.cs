using System.Text.RegularExpressions;
using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

/// <summary>A finding in the library editor, tied to the definition it is about.</summary>
public record LibraryIssue(Severity Severity, IDefinition Definition, string Message)
{
    public string SeverityText => Severity.ToString();
    public string Where => Definition.DisplayName;
}

/// <summary>
/// The rules behind the library editor: creating definitions with stable ids, adding and removing
/// connections/channels/connectors without leaving dangling references, generating channels,
/// and checking the library. No WPF here; the editor window only calls these.
/// </summary>
public static partial class LibraryEditService
{
    public static readonly string[] DefaultDeviceCategories =
        ["Sensor", "Switch", "Valve", "Motor", "Actuator", "Encoder", "Transducer", "Operator device", "Safety device", "Indicator"];

    public static readonly string[] DefaultHardwareCategories =
        ["Coupler", "Digital input", "Digital output", "Analog input", "Analog output", "Safety", "Encoder interface",
         "Communication", "Motion", "Drive", "Power"];

    public static readonly string[] DefaultConnectorTypes =
        ["M8 3-pin", "M8 4-pin", "M12 A-coded 4-pin", "M12 A-coded 5-pin", "M12 A-coded 8-pin", "M12 D-coded 4-pin",
         "M23 12-pin", "M23 19-pin", "7/8\" 4-pin", "RJ45"];

    // ---- Ids ----

    /// <summary>"Panasonic GX-H8A-P" -> "panasonic-gx-h8a-p".</summary>
    public static string Slug(string text)
    {
        var s = NonAlnum().Replace(text.Trim().ToLowerInvariant(), "-").Trim('-');
        return s == "" ? "item" : s;
    }

    /// <summary>The wanted id, or wanted-2, wanted-3, ... if it is taken.</summary>
    public static string UniqueId(string wanted, IEnumerable<string> existing)
    {
        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(wanted)) return wanted;
        for (var i = 2; ; i++)
            if (!taken.Contains($"{wanted}-{i}")) return $"{wanted}-{i}";
    }

    private static IEnumerable<string> AllIds(DefinitionSet lib) => lib.Devices.Select(d => d.Id).Concat(lib.Hardware.Select(h => h.Id));

    // ---- Definitions ----

    public static DeviceDefinition NewDevice(DefinitionSet lib, string manufacturer, string partNumber, string? category = null)
    {
        var d = new DeviceDefinition
        {
            Id = UniqueId(Slug($"{manufacturer} {partNumber}"), AllIds(lib)),
            Manufacturer = manufacturer.Trim(), PartNumber = partNumber.Trim(), Category = NullIfBlank(category),
        };
        lib.Devices.Add(d);
        return d;
    }

    public static HardwareDefinition NewHardware(DefinitionSet lib, string manufacturer, string partNumber, string? category = null)
    {
        var h = new HardwareDefinition
        {
            Id = UniqueId(Slug($"{manufacturer} {partNumber}"), AllIds(lib)),
            Manufacturer = manufacturer.Trim(), PartNumber = partNumber.Trim(), Category = NullIfBlank(category),
        };
        lib.Hardware.Add(h);
        return h;
    }

    /// <summary>A full copy with a new id, placed right after the original. The copy is not verified.</summary>
    public static IDefinition Duplicate(DefinitionSet lib, IDefinition def)
    {
        switch (def)
        {
            case DeviceDefinition d:
            {
                var copy = YamlFiles.Clone(d);
                copy.Id = UniqueId(d.Id + "-copy", AllIds(lib));
                copy.PartNumber = d.PartNumber + " (copy)";
                copy.Verified = null;
                lib.Devices.Insert(lib.Devices.IndexOf(d) + 1, copy);
                return copy;
            }
            case HardwareDefinition h:
            {
                var copy = YamlFiles.Clone(h);
                copy.Id = UniqueId(h.Id + "-copy", AllIds(lib));
                copy.PartNumber = h.PartNumber + " (copy)";
                copy.Verified = null;
                lib.Hardware.Insert(lib.Hardware.IndexOf(h) + 1, copy);
                return copy;
            }
            default: throw new ArgumentException("Unknown definition type", nameof(def));
        }
    }

    public static void Delete(DefinitionSet lib, IDefinition def)
    {
        if (def is DeviceDefinition d) lib.Devices.Remove(d);
        else if (def is HardwareDefinition h) lib.Hardware.Remove(h);
    }

    // ---- Connections, channels, connectors ----

    public static ConnectionDefinition AddConnection(DeviceDefinition d, string name, string type)
    {
        var c = new ConnectionDefinition
        {
            Id = UniqueId(Slug(name), d.Connections.Select(x => x.Id)),
            Name = name.Trim(), Type = type,
        };
        d.Connections.Add(c);
        return c;
    }

    /// <summary>Removes a connection and clears any "supplied by" that pointed at it.</summary>
    public static void RemoveConnection(DeviceDefinition d, ConnectionDefinition c)
    {
        d.Connections.Remove(c);
        foreach (var other in d.Connections.Where(x => x.SuppliedBy == c.Id)) other.SuppliedBy = null;
    }

    public static ChannelDefinition AddChannel(HardwareDefinition h, string label, string type)
    {
        var c = new ChannelDefinition
        {
            Id = UniqueId(PortIdPrefix(type) + Slug(label).Replace("-", ""), h.Channels.Select(x => x.Id)),
            Label = label.Trim(), Type = type,
        };
        h.Channels.Add(c);
        return c;
    }

    /// <summary>
    /// Adds count channels of one type, labelled firstLabel, firstLabel+1, ... (e.g. 16 × DigitalInput 24V, labels 1-16).
    /// Ids are a short type prefix plus the label: di1, di2, ...
    /// </summary>
    public static List<ChannelDefinition> GenerateChannels(HardwareDefinition h, int count, string type, int firstLabel,
        IReadOnlyDictionary<string, string> attributes, bool shared = false)
    {
        var added = new List<ChannelDefinition>();
        for (var i = 0; i < count; i++)
        {
            var c = AddChannel(h, (firstLabel + i).ToString(), type);
            c.Attributes = attributes.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value.Trim());
            c.Shared = shared;
            added.Add(c);
        }
        return added;
    }

    /// <summary>Short id prefix per type: di, do, ai, ...</summary>
    public static string PortIdPrefix(string type) => type switch
    {
        InterfaceTypes.DigitalInput or InterfaceTypes.DigitalInputNPN => "di",
        InterfaceTypes.DigitalOutput or InterfaceTypes.DigitalOutputNPN => "do",
        InterfaceTypes.AnalogInput => "ai",
        InterfaceTypes.AnalogOutput => "ao",
        InterfaceTypes.SafeInput => "si",
        InterfaceTypes.SafeOutput => "so",
        InterfaceTypes.MotorPower => "m",
        InterfaceTypes.Supply => "v",
        InterfaceTypes.Common => "gnd",
        InterfaceTypes.SSI or InterfaceTypes.IncrementalEncoder or InterfaceTypes.OCT or InterfaceTypes.Resolver => "enc",
        _ => "ch",
    };

    public static ConnectorDefinition AddConnector(IDefinition d, string name, string? type)
    {
        var c = new ConnectorDefinition
        {
            Id = UniqueId(Slug(name), d.Connectors.Select(x => x.Id)),
            Name = name.Trim(), Type = NullIfBlank(type),
        };
        d.Connectors.Add(c);
        return c;
    }

    /// <summary>Removes a connector; connections/channels that were on it keep their pins but no longer point at it.</summary>
    public static void RemoveConnector(IDefinition d, ConnectorDefinition c)
    {
        d.Connectors.Remove(c);
        foreach (var p in Ports(d).Where(p => p.Connector == c.Id)) p.Connector = null;
    }

    public static IEnumerable<IPortDefinition> Ports(IDefinition d) => d switch
    {
        DeviceDefinition dev => dev.Connections,
        HardwareDefinition hw => hw.Channels,
        _ => [],
    };

    /// <summary>Moves an item up (-1) or down (+1) within its list.</summary>
    public static void Move<T>(List<T> list, T item, int delta)
    {
        var i = list.IndexOf(item);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        list.RemoveAt(i);
        list.Insert(j, item);
    }

    // ---- Suggestions ----

    /// <summary>The default categories plus every category already used, sorted.</summary>
    public static List<string> Categories(IEnumerable<IDefinition> defs, IEnumerable<string> defaults) =>
        defaults.Concat(defs.Select(d => d.Category).OfType<string>().Where(c => c.Trim() != ""))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static List<string> ConnectorTypes(DefinitionSet lib) =>
        DefaultConnectorTypes
            .Concat(lib.Devices.SelectMany(d => d.Connectors).Concat(lib.Hardware.SelectMany(h => h.Connectors))
                .Select(c => c.Type).OfType<string>().Where(t => t.Trim() != ""))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    // ---- Checks ----

    /// <summary>
    /// Everything the editor flags. Errors block saving; warnings don't.
    /// </summary>
    public static List<LibraryIssue> Check(DefinitionSet lib)
    {
        var issues = new List<LibraryIssue>();
        void Err(IDefinition d, string m) => issues.Add(new LibraryIssue(Severity.Error, d, m));
        void Warn(IDefinition d, string m) => issues.Add(new LibraryIssue(Severity.Warning, d, m));

        var all = lib.Devices.Cast<IDefinition>().Concat(lib.Hardware).ToList();
        foreach (var g in all.GroupBy(d => d.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var d in g) Err(d, $"Id '{d.Id}' is used by {g.Count()} definitions.");
        foreach (var g in all.Where(d => d.PartNumber.Trim() != "")
                     .GroupBy(d => (d is DeviceDefinition, d.Manufacturer.Trim().ToLowerInvariant(), d.PartNumber.Trim().ToLowerInvariant()))
                     .Where(g => g.Count() > 1))
            foreach (var d in g) Warn(d, $"{g.Count()} definitions have this manufacturer and part number.");

        foreach (var d in all)
        {
            if (d.PartNumber.Trim() == "") Err(d, "Part number is empty.");
            var ports = Ports(d).ToList();
            var portWord = d is DeviceDefinition ? "connection" : "channel";
            if (ports.Count == 0) Warn(d, $"No {portWord}s yet.");

            foreach (var g in ports.GroupBy(p => p.Id).Where(g => g.Count() > 1))
                Err(d, $"Duplicate {portWord} id '{g.Key}'.");
            foreach (var g in d.Connectors.GroupBy(c => c.Id).Where(g => g.Count() > 1))
                Err(d, $"Duplicate connector id '{g.Key}'.");

            var connectorIds = d.Connectors.Select(c => c.Id).ToHashSet();
            foreach (var c in d.Connectors.Where(c => c.Name.Trim() == ""))
                Warn(d, $"Connector '{c.Id}' has no name.");

            foreach (var p in ports)
            {
                var name = PortName(p);
                if (p.Type.Trim() == "") Err(d, $"{Cap(portWord)} '{name}' has no type.");
                else if (!InterfaceTypes.All.Contains(p.Type)) Warn(d, $"{Cap(portWord)} '{name}': unknown type '{p.Type}'.");
                if (name.Trim() == "") Warn(d, $"{Cap(portWord)} '{p.Id}' has no {(d is DeviceDefinition ? "name" : "label")}.");
                if (!string.IsNullOrEmpty(p.Connector) && !connectorIds.Contains(p.Connector!))
                    Warn(d, $"{Cap(portWord)} '{name}' is on connector '{p.Connector}', which doesn't exist.");
                if (p.Attributes.TryGetValue(AttributeKeys.Voltage, out var v) && v != AttributeKeys.TidyVoltage(v))
                    Warn(d, $"{Cap(portWord)} '{name}': voltage '{v}' would compare as '{AttributeKeys.TidyVoltage(v)}'.");
            }

            // The same pin used twice on one connector.
            foreach (var g in ports.Where(p => !string.IsNullOrEmpty(p.Connector) && !string.IsNullOrWhiteSpace(p.Pins))
                         .SelectMany(p => SplitPins(p.Pins!).Select(pin => (p, pin)))
                         .GroupBy(x => (x.p.Connector, x.pin.ToUpperInvariant()))
                         .Where(g => g.Select(x => x.p).Distinct().Count() > 1))
            {
                var connName = d.Connectors.FirstOrDefault(c => c.Id == g.Key.Connector)?.Name ?? g.Key.Connector;
                Warn(d, $"Pin {g.Key.Item2} on {connName} is used by {string.Join(" and ", g.Select(x => $"'{PortName(x.p)}'").Distinct())}.");
            }

            if (d is DeviceDefinition dev)
            {
                foreach (var c in dev.Connections)
                {
                    if (c.Type == InterfaceTypes.Supply && c.CurrentDraw_mA == null && string.IsNullOrEmpty(c.SuppliedBy))
                        Warn(d, $"Supply '{c.Name}' has no current draw.");
                    if (!string.IsNullOrEmpty(c.SuppliedBy))
                    {
                        if (!InterfaceTypes.IsPower(c.Type)) Warn(d, $"'{c.Name}' has 'supplied by' set but isn't a Supply/Common connection.");
                        else if (c.SuppliedBy == c.Id || dev.Connections.All(x => x.Id != c.SuppliedBy))
                            Warn(d, $"'{c.Name}' is supplied by '{c.SuppliedBy}', which isn't another connection of this device.");
                    }
                }
            }
        }
        return issues.OrderBy(i => i.Severity).ThenBy(i => i.Definition.DisplayName).ToList();
    }

    public static string PortName(IPortDefinition p) => p switch
    {
        ConnectionDefinition c => c.Name,
        ChannelDefinition c => c.Label,
        _ => p.Id,
    };

    /// <summary>"D,E" / "1 5" / "1;2" -> D, E / 1, 5 / 1, 2.</summary>
    public static IEnumerable<string> SplitPins(string pins) =>
        pins.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>"k=v; k2=v2" for the attributes that don't have their own column.</summary>
    public static string FormatOtherAttributes(Dictionary<string, string> attrs) =>
        string.Join("; ", attrs.Where(kv => !AttributeKeys.Known.Contains(kv.Key)).Select(kv => $"{kv.Key}={kv.Value}"));

    /// <summary>Replaces the non-column attributes with the parsed "k=v; k2=v2" text. Malformed parts are ignored.</summary>
    public static void SetOtherAttributes(Dictionary<string, string> attrs, string text)
    {
        foreach (var key in attrs.Keys.Where(k => !AttributeKeys.Known.Contains(k)).ToList()) attrs.Remove(key);
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            if (key != "" && value != "" && !AttributeKeys.Known.Contains(key)) attrs[key] = value;
        }
    }

    public static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnum();
}
