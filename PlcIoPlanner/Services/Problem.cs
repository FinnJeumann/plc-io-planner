namespace PlcIoPlanner.Services;

public enum Severity { Error, Warning, Info }

/// <summary>
/// Anything the user should look at: a load/integrity error, an unassigned signal, an unverified link...
/// NodeId/HardwareId let the Problems tab jump to the item.
/// </summary>
public class Problem
{
    public Severity Severity { get; init; }
    public string Message { get; init; } = "";
    public string? NodeId { get; init; }
    public string? HardwareId { get; init; }

    public static Problem Error(string msg, string? nodeId = null, string? hwId = null) =>
        new() { Severity = Severity.Error, Message = msg, NodeId = nodeId, HardwareId = hwId };
    public static Problem Warning(string msg, string? nodeId = null, string? hwId = null) =>
        new() { Severity = Severity.Warning, Message = msg, NodeId = nodeId, HardwareId = hwId };
    public static Problem Info(string msg, string? nodeId = null, string? hwId = null) =>
        new() { Severity = Severity.Info, Message = msg, NodeId = nodeId, HardwareId = hwId };

    public override string ToString() => $"{Severity}: {Message}";
}
