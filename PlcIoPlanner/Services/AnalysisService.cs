using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

public enum ConnStatus
{
    Assigned,
    Unverified,     // assigned, but some attribute couldn't be checked
    Incompatible,   // assigned, but no longer compatible (e.g. a definition changed) - needs attention
    Unassigned,     // signal/interface with no channel
    Unsupplied,     // Supply/Common with no terminal point or bus
    SuppliedVia,    // Supply/Common powered through another connection of the device (e.g. IO-Link), which is assigned
}

/// <summary>One row of a device's connection list, with everything the Details panel shows.</summary>
public class ConnectionRow
{
    public required Node Device { get; init; }
    public required ConnectionDefinition Connection { get; init; }
    public Assignment? Assignment { get; init; }
    public ConnStatus Status { get; init; }
    public string AssignedTo { get; init; } = "";
    public string Note { get; init; } = "";
    public bool CrossCabinet { get; init; }

    public string Name => Connection.Name;
    public string Type => Connection.Type;
    public string AttributesText => string.Join(", ", Connection.Attributes.Select(a => $"{a.Key}={a.Value}"))
                                    + (Connection.CurrentDraw_mA is { } mA ? $"{(Connection.Attributes.Count > 0 ? ", " : "")}{mA} mA" : "");
    public string StatusText => Status.ToString() + (CrossCabinet ? " (other cabinet)" : "");
}

/// <summary>One row of the I/O Count tab.</summary>
public class CountRow
{
    public string Cabinet { get; init; } = "";
    public string Type { get; init; } = "";
    public int Required { get; init; }
    public int Assigned { get; init; }
    public int Unassigned => Required - Assigned;
    /// <summary>Exclusive channels of this type in this cabinet that nothing uses yet.</summary>
    public int FreeChannels { get; init; }
    /// <summary>
    /// How many more channels of this type the cabinet needs to cover everything unassigned.
    /// Blank for Supply/Common, since those can also go on a supply bus.
    /// </summary>
    public string Short => InterfaceTypes.IsPower(Type) || Unassigned <= FreeChannels ? "" : (Unassigned - FreeChannels).ToString();
    public string Devices { get; init; } = "";
}

/// <summary>
/// Everything derived from the project: connection statuses, counts and problems.
/// Nothing here is stored; it is recalculated from the project whenever the UI refreshes,
/// so it can never be out of date.
/// </summary>
public class AnalysisService(ProjectService ps, AssignmentService assign)
{
    public List<ConnectionRow> ConnectionRows(Node device)
    {
        var def = ps.DeviceDef(device.DefinitionId);
        if (def == null) return [];
        var cab = ps.EffectiveCabinetId(device);
        return def.Connections.Select(c => BuildRow(device, def, c, cab)).ToList();
    }

    private ConnectionRow BuildRow(Node device, DeviceDefinition def, ConnectionDefinition conn, string? deviceCabinet)
    {
        var a = assign.Find(device.Id, conn.Id);
        if (a == null && InterfaceTypes.IsPower(conn.Type) && !string.IsNullOrEmpty(conn.SuppliedBy))
        {
            // Powered through another connection of the same device: supplied once that one is assigned.
            var via = def.Connections.FirstOrDefault(c => c.Id == conn.SuppliedBy);
            var viaName = via?.Name ?? conn.SuppliedBy;
            var viaAssigned = via != null && assign.Find(device.Id, via.Id) != null;
            return new ConnectionRow
            {
                Device = device, Connection = conn,
                Status = viaAssigned ? ConnStatus.SuppliedVia : ConnStatus.Unsupplied,
                AssignedTo = $"via {viaName}",
                Note = viaAssigned ? "" : $"supplied via {viaName}, which is not assigned",
            };
        }
        if (a == null)
            return new ConnectionRow
            {
                Device = device, Connection = conn,
                Status = InterfaceTypes.IsPower(conn.Type) ? ConnStatus.Unsupplied : ConnStatus.Unassigned,
            };

        CompatResult compat;
        string to;
        string? targetCabinet;
        if (a.IsChannel)
        {
            var hw = ps.FindHardware(a.HardwareId);
            var ch = hw == null ? null : assign.Channel(hw, a.ChannelId!);
            compat = ch == null ? new CompatResult(CompatLevel.Blocked, "channel no longer exists") : CompatibilityService.Check(conn, ch);
            to = hw == null ? "(missing hardware)" : $"{hw.Designation} ch {ch?.Label ?? a.ChannelId}";
            targetCabinet = hw?.CabinetId;
        }
        else
        {
            var bus = ps.FindSupplyBus(a.SupplyBusId);
            compat = bus == null ? new CompatResult(CompatLevel.Blocked, "supply bus no longer exists") : CompatibilityService.Check(conn, bus);
            to = bus == null ? "(missing bus)" : $"bus: {bus.Name}";
            targetCabinet = bus?.CabinetId;
        }

        return new ConnectionRow
        {
            Device = device, Connection = conn, Assignment = a, AssignedTo = to, Note = compat.Reason,
            Status = compat.Level switch
            {
                CompatLevel.Ok => ConnStatus.Assigned,
                CompatLevel.Unverified => ConnStatus.Unverified,
                _ => ConnStatus.Incompatible,
            },
            CrossCabinet = deviceCabinet != null && targetCabinet != null && deviceCabinet != targetCabinet,
        };
    }

    public List<ConnectionRow> AllConnectionRows() =>
        ps.AllDevices().SelectMany(ConnectionRows).ToList();

    /// <summary>Required/assigned/free per cabinet and interface type. This replaces the hand-counted columns.</summary>
    public List<CountRow> Counts()
    {
        var rows = AllConnectionRows()
            // Power supplied through another connection needs no terminal point of its own.
            .Where(r => !(InterfaceTypes.IsPower(r.Type) && !string.IsNullOrEmpty(r.Connection.SuppliedBy))).ToList();
        var cabinetIds = rows.Select(r => ps.EffectiveCabinetId(r.Device))
            .Concat(ps.Project.Hardware.Select(h => h.CabinetId)).Distinct().ToList();

        var result = new List<CountRow>();
        foreach (var cabId in cabinetIds)
        {
            var inCab = rows.Where(r => ps.EffectiveCabinetId(r.Device) == cabId).ToList();
            var freeByType = FreeChannels(cabId);
            var types = inCab.Select(r => r.Type).Concat(freeByType.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var type in types.OrderBy(TypeOrder))
            {
                var ofType = inCab.Where(r => r.Type.Equals(type, StringComparison.OrdinalIgnoreCase)).ToList();
                result.Add(new CountRow
                {
                    Cabinet = ps.CabinetName(cabId),
                    Type = type,
                    Required = ofType.Count,
                    Assigned = ofType.Count(r => r.Assignment != null),
                    FreeChannels = freeByType.GetValueOrDefault(type),
                    Devices = string.Join(", ", ofType.GroupBy(r => r.Device.Name)
                        .Select(g => g.Count() > 1 ? $"{g.Key} (x{g.Count()})" : g.Key)),
                });
            }
        }
        return result;
    }

    /// <summary>Sort known types in the order of InterfaceTypes.All; unknown types go last.</summary>
    private static int TypeOrder(string type)
    {
        var i = Array.IndexOf(InterfaceTypes.All, type);
        return i < 0 ? int.MaxValue : i;
    }

    private Dictionary<string, int> FreeChannels(string? cabinetId)
    {
        var free = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var hw in ps.HardwareIn(cabinetId))
        {
            var def = ps.HardwareDef(hw.DefinitionId);
            if (def == null) continue;
            foreach (var ch in def.Channels.Where(c => !c.Shared))
                if (assign.OnChannel(hw.Id, ch.Id).Count == 0)
                    free[ch.Type] = free.GetValueOrDefault(ch.Type) + 1;
        }
        return free;
    }

    /// <summary>Total current of Supply connections tied to a bus (directly). Unknown draws are counted separately.</summary>
    public (double total_mA, int unknown) BusLoad(SupplyBus bus)
    {
        double total = 0; int unknown = 0;
        foreach (var a in assign.OnSupplyBus(bus.Id))
        {
            var node = ps.FindNode(a.DeviceId);
            var conn = node == null ? null : assign.Connection(node, a.ConnectionId);
            if (conn == null || conn.Type != InterfaceTypes.Supply) continue;
            if (conn.CurrentDraw_mA is { } mA) total += mA; else unknown++;
        }
        return (total, unknown);
    }

    /// <summary>Design problems for the Problems tab (as opposed to file-integrity errors).</summary>
    public List<Problem> Problems()
    {
        var list = new List<Problem>();
        foreach (var dev in ps.AllDevices())
        {
            var path = ps.PathText(dev);
            if (ps.DeviceDef(dev.DefinitionId) == null)
            {
                list.Add(Problem.Error($"{path}: definition '{dev.DefinitionId}' is missing", dev.Id));
                continue;
            }
            if (ps.EffectiveCabinetId(dev) == null)
                list.Add(Problem.Warning($"{path}: no cabinet set (set one on the device or a parent group)", dev.Id));

            foreach (var r in ConnectionRows(dev))
            {
                var what = $"{path} / {r.Name} ({r.Type})";
                switch (r.Status)
                {
                    case ConnStatus.Incompatible: list.Add(Problem.Error($"{what}: incompatible with {r.AssignedTo}: {r.Note}", dev.Id)); break;
                    case ConnStatus.Unassigned: list.Add(Problem.Warning($"{what}: unassigned", dev.Id)); break;
                    case ConnStatus.Unsupplied: list.Add(Problem.Warning($"{what}: unsupplied" + (r.Note != "" ? $" ({r.Note})" : ""), dev.Id)); break;
                    case ConnStatus.Unverified: list.Add(Problem.Info($"{what}: unverified on {r.AssignedTo}: {r.Note}", dev.Id)); break;
                }
                if (r.CrossCabinet)
                    list.Add(Problem.Info($"{what}: assigned to {r.AssignedTo}, which is in a different cabinet than the device", dev.Id));
            }
        }
        return list.OrderBy(p => p.Severity).ToList();
    }
}
