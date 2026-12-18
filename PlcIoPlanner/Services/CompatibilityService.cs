using System.Globalization;
using System.Text.RegularExpressions;
using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

public enum CompatLevel
{
    /// <summary>Types match and every attribute both sides define agrees.</summary>
    Ok,
    /// <summary>Types match, but some attribute is set on only one side, so it can't be checked.</summary>
    Unverified,
    /// <summary>Wrong type, or an attribute set on both sides disagrees. Never allowed.</summary>
    Blocked,
}

public record CompatResult(CompatLevel Level, string Reason)
{
    public static readonly CompatResult Ok = new(CompatLevel.Ok, "");
}

/// <summary>
/// Decides whether a device connection may be linked to a channel or supply bus (REQUIREMENTS.md §8).
/// Rules:
///  1. Interface types must be equal (DigitalInput vs DigitalInputNPN are different types).
///  2. An attribute set on BOTH sides must agree (signalRange: device range must fit in the channel range).
///  3. An attribute set on only ONE side makes the link Unverified - missing data is never assumed compatible.
/// </summary>
public static partial class CompatibilityService
{
    public static CompatResult Check(ConnectionDefinition conn, ChannelDefinition channel)
    {
        if (!string.Equals(conn.Type, channel.Type, StringComparison.OrdinalIgnoreCase))
            return new(CompatLevel.Blocked, $"type {conn.Type} does not match channel type {channel.Type}");
        return CheckAttributes(conn.Attributes, channel.Attributes);
    }

    public static CompatResult Check(ConnectionDefinition conn, SupplyBus bus)
    {
        if (!InterfaceTypes.IsPower(conn.Type))
            return new(CompatLevel.Blocked, $"only Supply/Common connections can go on a supply bus (this is {conn.Type})");
        var busAttrs = new Dictionary<string, string> { [AttributeKeys.Voltage] = bus.Voltage };
        // Only voltage matters for a bus; other device attributes are irrelevant here.
        var connAttrs = conn.Attributes
            .Where(a => a.Key.Equals(AttributeKeys.Voltage, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(a => a.Key, a => a.Value);
        return CheckAttributes(connAttrs, busAttrs);
    }

    private static CompatResult CheckAttributes(Dictionary<string, string> device, Dictionary<string, string> target)
    {
        var dev = new Dictionary<string, string>(device, StringComparer.OrdinalIgnoreCase);
        var tgt = new Dictionary<string, string>(target, StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();

        foreach (var key in dev.Keys.Union(tgt.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k))
        {
            var onDev = dev.TryGetValue(key, out var dv) && !string.IsNullOrWhiteSpace(dv);
            var onTgt = tgt.TryGetValue(key, out var tv) && !string.IsNullOrWhiteSpace(tv);

            if (onDev && onTgt)
            {
                var r = key.Equals(AttributeKeys.SignalRange, StringComparison.OrdinalIgnoreCase)
                    ? CompareRange(dv!, tv!)
                    : (Normalize(dv!) == Normalize(tv!) ? CompatResult.Ok
                        : new CompatResult(CompatLevel.Blocked, $"{key}: device is {dv}, target is {tv}"));
                if (r.Level != CompatLevel.Ok) return r;   // first blocking reason wins
            }
            else if (onDev || onTgt)
            {
                missing.Add($"{key} not set on {(onDev ? "target" : "device")}");
            }
        }

        return missing.Count == 0 ? CompatResult.Ok : new(CompatLevel.Unverified, string.Join("; ", missing));
    }

    /// <summary>"24 Vdc", "24V", "24VDC" all compare equal; case and spaces ignored.</summary>
    private static string Normalize(string v)
    {
        var s = v.Replace(" ", "").ToLowerInvariant();
        if (s.EndsWith("vdc")) s = s[..^2];
        return s;
    }

    /// <summary>The device's range must fit inside the target's range, in the same unit.</summary>
    private static CompatResult CompareRange(string device, string target)
    {
        if (Normalize(device) == Normalize(target)) return CompatResult.Ok;
        var d = ParseRange(device);
        var t = ParseRange(target);
        if (d == null || t == null)
            return new(CompatLevel.Unverified, $"signalRange: can't compare '{device}' with '{target}'");
        if (!d.Value.unit.Equals(t.Value.unit, StringComparison.OrdinalIgnoreCase))
            return new(CompatLevel.Blocked, $"signalRange: device is {device}, target is {target}");
        if (d.Value.lo < t.Value.lo || d.Value.hi > t.Value.hi)
            return new(CompatLevel.Blocked, $"signalRange: device range {device} does not fit in {target}");
        return CompatResult.Ok;
    }

    [GeneratedRegex(@"^\s*(?<lo>[-+]?\d+(\.\d+)?)\s*(-|to|\.\.)\s*(?<hi>[-+]?\d+(\.\d+)?)\s*(?<unit>[a-zA-Z]+)\s*$")]
    private static partial Regex RangeRegex();

    [GeneratedRegex(@"^\s*±\s*(?<v>\d+(\.\d+)?)\s*(?<unit>[a-zA-Z]+)\s*$")]
    private static partial Regex PlusMinusRegex();

    internal static (double lo, double hi, string unit)? ParseRange(string s)
    {
        var inv = CultureInfo.InvariantCulture;
        var m = RangeRegex().Match(s);
        if (m.Success)
            return (double.Parse(m.Groups["lo"].Value, inv), double.Parse(m.Groups["hi"].Value, inv), m.Groups["unit"].Value);
        m = PlusMinusRegex().Match(s);
        if (m.Success)
        {
            var v = double.Parse(m.Groups["v"].Value, inv);
            return (-v, v, m.Groups["unit"].Value);
        }
        return null;
    }
}
