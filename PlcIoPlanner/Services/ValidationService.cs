using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

/// <summary>
/// Integrity checks run when a file is opened: duplicate IDs, links to things that don't exist,
/// channels claimed twice... Errors here mean the file was damaged (usually by hand editing),
/// and the project opens read-only so nothing gets overwritten.
/// Design issues like "unassigned signal" are NOT checked here; see AnalysisService.Problems.
/// </summary>
public static class ValidationService
{
    /// <summary>Replaces nulls (e.g. from "children:" with nothing after it) with empty lists so the rest of the code can rely on them.</summary>
    public static void Normalize(Project p)
    {
        p.Cabinets ??= [];
        p.SupplyBuses ??= [];
        p.Tree ??= [];
        p.Hardware ??= [];
        p.Assignments ??= [];
        p.Definitions ??= new();
        Normalize(p.Definitions);
        foreach (var n in new ProjectService(p).AllNodes()) n.Children ??= [];
    }

    public static void Normalize(DefinitionSet d)
    {
        d.Devices ??= [];
        d.Hardware ??= [];
        foreach (var dev in d.Devices)
        {
            dev.Connections ??= [];
            dev.Connectors ??= [];
            foreach (var c in dev.Connections) c.Attributes ??= [];
        }
        foreach (var hw in d.Hardware)
        {
            hw.Channels ??= [];
            hw.Connectors ??= [];
            foreach (var c in hw.Channels) c.Attributes ??= [];
        }
    }

    public static List<Problem> Validate(Project p)
    {
        var errors = new List<Problem>();
        var ps = new ProjectService(p);

        if (p.SchemaVersion > Project.CurrentSchemaVersion)
            errors.Add(Problem.Error($"File is schema version {p.SchemaVersion}, this app only understands up to {Project.CurrentSchemaVersion}. Update the app."));

        errors.AddRange(ValidateDefinitions(p.Definitions, "project"));

        // Unique IDs across everything a link can point to.
        var allIds = ps.AllNodes().Select(n => (n.Id, what: $"tree node '{n.Name}'"))
            .Concat(p.Hardware.Select(h => (h.Id, what: $"hardware '{h.Designation}'")))
            .Concat(p.Cabinets.Select(c => (c.Id, what: $"cabinet '{c.Name}'")))
            .Concat(p.SupplyBuses.Select(b => (b.Id, what: $"supply bus '{b.Name}'")));
        foreach (var x in allIds.Where(x => string.IsNullOrWhiteSpace(x.Id)))
            errors.Add(Problem.Error($"{x.what} has no id."));
        foreach (var g in allIds.Where(x => !string.IsNullOrWhiteSpace(x.Id)).GroupBy(x => x.Id).Where(g => g.Count() > 1))
            errors.Add(Problem.Error($"Duplicate id '{g.Key}' used by: {string.Join(", ", g.Select(x => x.what))}."));

        var cabinetIds = p.Cabinets.Select(c => c.Id).ToHashSet();
        foreach (var n in ps.AllNodes())
        {
            if (n.CabinetId != null && !cabinetIds.Contains(n.CabinetId))
                errors.Add(Problem.Error($"Tree node '{n.Name}' refers to unknown cabinet '{n.CabinetId}'.", n.Id));
            if (n.IsDevice && ps.DeviceDef(n.DefinitionId) == null)
                errors.Add(Problem.Error($"Device '{n.Name}' refers to unknown definition '{n.DefinitionId}'.", n.Id));
            if (n.IsDevice && n.Children.Count > 0)
                errors.Add(Problem.Error($"Device '{n.Name}' has children; only groups can.", n.Id));
        }
        foreach (var h in p.Hardware)
        {
            if (h.CabinetId != null && !cabinetIds.Contains(h.CabinetId))
                errors.Add(Problem.Error($"Hardware '{h.Designation}' refers to unknown cabinet '{h.CabinetId}'.", hwId: h.Id));
            if (ps.HardwareDef(h.DefinitionId) == null)
                errors.Add(Problem.Error($"Hardware '{h.Designation}' refers to unknown definition '{h.DefinitionId}'.", hwId: h.Id));
        }
        foreach (var b in p.SupplyBuses.Where(b => b.CabinetId != null && !cabinetIds.Contains(b.CabinetId)))
            errors.Add(Problem.Error($"Supply bus '{b.Name}' refers to unknown cabinet '{b.CabinetId}'."));

        // Assignments
        var assign = new AssignmentService(ps);
        var seenConn = new HashSet<(string, string)>();
        var claimed = new Dictionary<(string, string), string>();
        foreach (var a in p.Assignments)
        {
            var label = $"Assignment {a.DeviceId}/{a.ConnectionId}";
            var dev = ps.FindNode(a.DeviceId);
            if (dev is not { IsDevice: true }) { errors.Add(Problem.Error($"{label}: device '{a.DeviceId}' not found.")); continue; }
            label = $"Assignment {dev.Name}/{a.ConnectionId}";
            if (assign.Connection(dev, a.ConnectionId) == null)
                errors.Add(Problem.Error($"{label}: connection '{a.ConnectionId}' not in the device's definition.", dev.Id));
            if (!seenConn.Add((a.DeviceId, a.ConnectionId)))
                errors.Add(Problem.Error($"{label}: connection is assigned more than once.", dev.Id));

            var hasChannel = a.HardwareId != null || a.ChannelId != null;
            var hasBus = a.SupplyBusId != null;
            if (hasChannel == hasBus)
            {
                errors.Add(Problem.Error($"{label}: must have either hardwareId+channelId or supplyBusId (exactly one).", dev.Id));
                continue;
            }
            if (hasBus)
            {
                if (ps.FindSupplyBus(a.SupplyBusId) == null)
                    errors.Add(Problem.Error($"{label}: unknown supply bus '{a.SupplyBusId}'.", dev.Id));
                continue;
            }
            var hw = ps.FindHardware(a.HardwareId);
            if (hw == null) { errors.Add(Problem.Error($"{label}: unknown hardware '{a.HardwareId}'.", dev.Id)); continue; }
            var ch = a.ChannelId == null ? null : assign.Channel(hw, a.ChannelId);
            if (ch == null) { errors.Add(Problem.Error($"{label}: {hw.Designation} has no channel '{a.ChannelId}'.", dev.Id)); continue; }
            if (!ch.Shared)
            {
                if (claimed.TryGetValue((hw.Id, ch.Id), out var first))
                    errors.Add(Problem.Error($"{label}: {hw.Designation} ch {ch.Label} is also assigned to {first}.", dev.Id));
                else
                    claimed[(hw.Id, ch.Id)] = dev.Name;
            }
        }
        return errors;
    }

    /// <summary>Checks that apply to both library files and a project's embedded definitions.</summary>
    public static List<Problem> ValidateDefinitions(DefinitionSet d, string where)
    {
        var errors = new List<Problem>();
        foreach (var g in d.Devices.GroupBy(x => x.Id).Where(g => g.Count() > 1))
            errors.Add(Problem.Error($"Duplicate device definition id '{g.Key}' in {where}."));
        foreach (var g in d.Hardware.GroupBy(x => x.Id).Where(g => g.Count() > 1))
            errors.Add(Problem.Error($"Duplicate hardware definition id '{g.Key}' in {where}."));

        foreach (var dev in d.Devices)
        {
            if (string.IsNullOrWhiteSpace(dev.Id)) errors.Add(Problem.Error($"A device definition ({dev.PartNumber}) in {where} has no id."));
            foreach (var g in dev.Connections.GroupBy(c => c.Id).Where(g => g.Count() > 1))
                errors.Add(Problem.Error($"Device definition '{dev.Id}' has duplicate connection id '{g.Key}'."));
            foreach (var c in dev.Connections.Where(c => !InterfaceTypes.All.Contains(c.Type)))
                errors.Add(Problem.Warning($"Device definition '{dev.Id}', connection '{c.Id}': unknown type '{c.Type}'."));
            CheckConnectors($"Device definition '{dev.Id}'", dev.Connectors, dev.Connections, errors);
            var connIds = dev.Connections.Select(c => c.Id).ToHashSet();
            foreach (var c in dev.Connections.Where(c => !string.IsNullOrEmpty(c.SuppliedBy)))
            {
                if (!InterfaceTypes.IsPower(c.Type))
                    errors.Add(Problem.Warning($"Device definition '{dev.Id}', connection '{c.Id}': 'supplied by' only applies to Supply/Common connections."));
                else if (!connIds.Contains(c.SuppliedBy!) || c.SuppliedBy == c.Id)
                    errors.Add(Problem.Warning($"Device definition '{dev.Id}', connection '{c.Id}': supplied by unknown connection '{c.SuppliedBy}'."));
            }
        }
        foreach (var hw in d.Hardware)
        {
            if (string.IsNullOrWhiteSpace(hw.Id)) errors.Add(Problem.Error($"A hardware definition ({hw.PartNumber}) in {where} has no id."));
            foreach (var g in hw.Channels.GroupBy(c => c.Id).Where(g => g.Count() > 1))
                errors.Add(Problem.Error($"Hardware definition '{hw.Id}' has duplicate channel id '{g.Key}'."));
            foreach (var c in hw.Channels.Where(c => !InterfaceTypes.All.Contains(c.Type)))
                errors.Add(Problem.Warning($"Hardware definition '{hw.Id}', channel '{c.Id}': unknown type '{c.Type}'."));
            CheckConnectors($"Hardware definition '{hw.Id}'", hw.Connectors, hw.Channels, errors);
        }
        return errors;
    }

    /// <summary>Connector ids unique; connections/channels only point at connectors that exist.</summary>
    private static void CheckConnectors(string what, List<ConnectorDefinition> connectors, IEnumerable<IPortDefinition> ports, List<Problem> errors)
    {
        foreach (var g in connectors.GroupBy(c => c.Id).Where(g => g.Count() > 1))
            errors.Add(Problem.Error($"{what} has duplicate connector id '{g.Key}'."));
        var ids = connectors.Select(c => c.Id).ToHashSet();
        foreach (var p in ports.Where(p => !string.IsNullOrEmpty(p.Connector) && !ids.Contains(p.Connector!)))
            errors.Add(Problem.Warning($"{what}, '{p.Id}': refers to unknown connector '{p.Connector}'."));
    }
}
