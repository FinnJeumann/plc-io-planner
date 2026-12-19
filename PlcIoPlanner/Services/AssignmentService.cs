using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

/// <summary>A place a connection could be assigned to, as offered in the "Assign..." list.</summary>
public class AssignTarget
{
    public HardwareInstance? Hardware { get; init; }
    public ChannelDefinition? Channel { get; init; }
    public SupplyBus? SupplyBus { get; init; }
    public CompatResult Compat { get; init; } = CompatResult.Ok;
    public bool SameCabinet { get; init; }
    public string Description { get; init; } = "";
    public override string ToString() => Description;
}

/// <summary>
/// Creating and removing links between device connections and channels / supply buses.
/// Invariants (REQUIREMENTS.md §10):
///  - a connection has at most one assignment;
///  - an exclusive channel has at most one assignment;
///  - a Blocked (incompatible) link is never created;
///  - nothing is ever reassigned automatically.
/// </summary>
public class AssignmentService(ProjectService ps)
{
    private Project Project => ps.Project;

    public Assignment? Find(string deviceId, string connectionId) =>
        Project.Assignments.FirstOrDefault(a => a.DeviceId == deviceId && a.ConnectionId == connectionId);

    public List<Assignment> OnChannel(string hardwareId, string channelId) =>
        Project.Assignments.Where(a => a.HardwareId == hardwareId && a.ChannelId == channelId).ToList();

    public List<Assignment> OnSupplyBus(string busId) =>
        Project.Assignments.Where(a => a.SupplyBusId == busId).ToList();

    public ConnectionDefinition? Connection(Node device, string connectionId) =>
        ps.DeviceDef(device.DefinitionId)?.Connections.FirstOrDefault(c => c.Id == connectionId);

    public ChannelDefinition? Channel(HardwareInstance hw, string channelId) =>
        ps.HardwareDef(hw.DefinitionId)?.Channels.FirstOrDefault(c => c.Id == channelId);

    /// <summary>
    /// Links a connection to a hardware channel. If the connection was already assigned elsewhere it moves.
    /// Throws InvalidOperationException with a user-readable reason if not allowed.
    /// </summary>
    public Assignment AssignToChannel(Node device, string connectionId, HardwareInstance hw, string channelId)
    {
        var conn = Connection(device, connectionId) ?? throw new InvalidOperationException($"'{device.Name}' has no connection '{connectionId}'.");
        var ch = Channel(hw, channelId) ?? throw new InvalidOperationException($"{hw.Designation} has no channel '{channelId}'.");

        var compat = CompatibilityService.Check(conn, ch);
        if (compat.Level == CompatLevel.Blocked)
            throw new InvalidOperationException($"Can't assign {device.Name} / {conn.Name} to {hw.Designation} ch {ch.Label}: {compat.Reason}.");

        if (!ch.Shared)
        {
            var other = OnChannel(hw.Id, ch.Id).FirstOrDefault(a => !(a.DeviceId == device.Id && a.ConnectionId == connectionId));
            if (other != null)
            {
                var otherName = ps.FindNode(other.DeviceId)?.Name ?? other.DeviceId;
                throw new InvalidOperationException($"{hw.Designation} ch {ch.Label} is already used by {otherName}.");
            }
        }

        Unassign(device.Id, connectionId);
        var a = new Assignment { DeviceId = device.Id, ConnectionId = connectionId, HardwareId = hw.Id, ChannelId = ch.Id };
        Project.Assignments.Add(a);
        return a;
    }

    /// <summary>Ties a Supply/Common connection straight to a supply bus.</summary>
    public Assignment AssignToSupplyBus(Node device, string connectionId, SupplyBus bus)
    {
        var conn = Connection(device, connectionId) ?? throw new InvalidOperationException($"'{device.Name}' has no connection '{connectionId}'.");
        var compat = CompatibilityService.Check(conn, bus);
        if (compat.Level == CompatLevel.Blocked)
            throw new InvalidOperationException($"Can't tie {device.Name} / {conn.Name} to {bus.Name}: {compat.Reason}.");

        Unassign(device.Id, connectionId);
        var a = new Assignment { DeviceId = device.Id, ConnectionId = connectionId, SupplyBusId = bus.Id };
        Project.Assignments.Add(a);
        return a;
    }

    /// <summary>Removes the link (if any). The channel becomes free.</summary>
    public bool Unassign(string deviceId, string connectionId)
    {
        var a = Find(deviceId, connectionId);
        return a != null && Project.Assignments.Remove(a);
    }

    /// <summary>
    /// The assignments a device would lose if it became <paramref name="newDef"/>: connections are matched by id,
    /// and a link is kept only if that connection still exists and is not Blocked on its channel / bus (§10).
    /// </summary>
    public List<Assignment> WouldFree(Node device, DeviceDefinition newDef) =>
        Project.Assignments.Where(a => a.DeviceId == device.Id).Where(a =>
        {
            var conn = newDef.Connections.FirstOrDefault(c => c.Id == a.ConnectionId);
            if (conn == null) return true;
            if (a.IsChannel)
            {
                var hw = ps.FindHardware(a.HardwareId);
                var ch = hw == null ? null : Channel(hw, a.ChannelId ?? "");
                return ch == null || CompatibilityService.Check(conn, ch).Level == CompatLevel.Blocked;
            }
            var bus = ps.FindSupplyBus(a.SupplyBusId);
            return bus == null || CompatibilityService.Check(conn, bus).Level == CompatLevel.Blocked;
        }).ToList();

    /// <summary>Points a device at another definition, keeping every assignment that still fits. Returns the ones removed.</summary>
    public List<Assignment> ChangeDefinition(Node device, DeviceDefinition newDef)
    {
        var freed = WouldFree(device, newDef);
        foreach (var a in freed) Project.Assignments.Remove(a);
        device.DefinitionId = newDef.Id;
        return freed;
    }

    /// <summary>"Output on EL1809(1) ch 3", for messages.</summary>
    public string Describe(Assignment a)
    {
        var device = ps.FindNode(a.DeviceId);
        var conn = device == null ? null : Connection(device, a.ConnectionId);
        var connName = $"{device?.Name ?? a.DeviceId} / {conn?.Name ?? a.ConnectionId}";
        if (!a.IsChannel) return $"{connName} on {ps.FindSupplyBus(a.SupplyBusId)?.Name ?? a.SupplyBusId}";
        var hw = ps.FindHardware(a.HardwareId);
        var ch = hw == null ? null : Channel(hw, a.ChannelId ?? "");
        return $"{connName} on {hw?.Designation ?? a.HardwareId} ch {ch?.Label ?? a.ChannelId}";
    }

    /// <summary>
    /// Everything this connection could be assigned to right now: free (or shared) compatible channels,
    /// plus supply buses for power connections. Blocked targets are left out. Sorted: same cabinet first,
    /// then Ok before Unverified, then hardware order.
    /// </summary>
    public List<AssignTarget> Targets(Node device, string connectionId)
    {
        var conn = Connection(device, connectionId);
        if (conn == null) return [];
        var cab = ps.EffectiveCabinetId(device);
        var result = new List<AssignTarget>();

        foreach (var hw in Project.Hardware)
        {
            var def = ps.HardwareDef(hw.DefinitionId);
            if (def == null) continue;
            foreach (var ch in def.Channels)
            {
                var compat = CompatibilityService.Check(conn, ch);
                if (compat.Level == CompatLevel.Blocked) continue;
                var users = OnChannel(hw.Id, ch.Id);
                var mine = users.Any(a => a.DeviceId == device.Id && a.ConnectionId == connectionId);
                if (!ch.Shared && users.Count > 0 && !mine) continue;
                result.Add(new AssignTarget
                {
                    Hardware = hw, Channel = ch, Compat = compat, SameCabinet = hw.CabinetId == cab,
                    Description = $"{ps.CabinetName(hw.CabinetId)} / {hw.Designation} ch {ch.Label}"
                                  + (ch.Shared ? " (shared)" : "")
                                  + (mine ? "  [current]" : "")
                                  + (compat.Level == CompatLevel.Unverified ? $"  — UNVERIFIED: {compat.Reason}" : ""),
                });
            }
        }

        if (InterfaceTypes.IsPower(conn.Type))
        {
            foreach (var bus in Project.SupplyBuses)
            {
                var compat = CompatibilityService.Check(conn, bus);
                if (compat.Level == CompatLevel.Blocked) continue;
                result.Add(new AssignTarget
                {
                    SupplyBus = bus, Compat = compat, SameCabinet = bus.CabinetId == cab,
                    Description = $"{ps.CabinetName(bus.CabinetId)} / supply bus: {bus.Name} ({bus.Voltage})"
                                  + (compat.Level == CompatLevel.Unverified ? $"  — UNVERIFIED: {compat.Reason}" : ""),
                });
            }
        }

        var hwOrder = Project.Hardware.Select((h, i) => (h, i)).ToDictionary(x => x.h, x => x.i);
        return result
            .OrderByDescending(t => t.SameCabinet)
            .ThenBy(t => t.Compat.Level)
            .ThenBy(t => t.Hardware != null ? hwOrder[t.Hardware] : int.MaxValue)
            .ToList();
    }
}
