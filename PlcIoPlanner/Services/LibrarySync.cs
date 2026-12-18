using System.IO;
using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

// Syncing the local library with a shared ("remote") one, e.g. on a network drive.
//
// Nothing happens automatically: Compare() lists every difference, the user picks an action
// per item, and Apply() writes. To tell "someone added X to the remote" apart from
// "I deleted X locally", we keep the sync base: what the remote looked like when the two
// were last in agreement (Data\sync-base.iolib.yaml). That is a classic three-way compare:
//
//   local == remote               -> identical
//   local == base, remote differs -> changed on the remote  (default: copy to local)
//   remote == base, local differs -> changed locally         (default: copy to remote)
//   both differ from base         -> conflict                (user picks, or merges)
//
// Items are matched by kind + id. Projects are never touched: they keep their own copies.

public enum DefKind { Device, Hardware }

public enum SyncState
{
    Same,
    RemoteAdded, RemoteChanged, RemoteDeleted,
    LocalAdded, LocalChanged, LocalDeleted,
    Conflict,
    // No sync base for this item (first sync), so we can only say "different":
    OnlyLocal, OnlyRemote, Different,
}

public enum SyncAction { Ignore, TakeRemote, TakeLocal, Merge }

public record SyncActionOption(SyncAction Action, string Label)
{
    public override string ToString() => Label;
}

/// <summary>The sync base file: a library, plus the ids that had no agreed version yet when it was written.</summary>
public class SyncBaseFile : LibraryFile
{
    /// <summary>Keys ("Device:id") whose difference was left undecided before there was ever a base for them.</summary>
    public List<string> Unsynced { get; set; } = [];
}

/// <summary>One library entry as seen on both sides, plus the user's decision.</summary>
public class SyncItem : ModelBase
{
    public DefKind Kind { get; init; }
    public string Id { get; init; } = "";
    public object? Local { get; init; }
    public object? Remote { get; init; }
    /// <summary>The entry in the sync base (null = not in the base).</summary>
    public object? Base { get; init; }
    /// <summary>False when there is no agreed earlier version to compare with (first sync).</summary>
    public bool HasBase { get; init; }
    public SyncState State { get; init; }
    public List<SyncActionOption> Options { get; init; } = [];

    private SyncAction _action;
    public SyncAction Action { get => _action; set => Set(ref _action, value); }

    /// <summary>The merged version, when Action is Merge.</summary>
    public object? Merged { get; set; }

    private bool _changedDuringReview;
    /// <summary>The remote (or local) copy changed while the user was reviewing; their earlier choice was reset.</summary>
    public bool ChangedDuringReview { get => _changedDuringReview; set => Set(ref _changedDuringReview, value); }

    public string Key => LibrarySyncService.Key(Kind, Id);
    public string KindText => Kind == DefKind.Device ? "Device" : "Hardware";
    public string LocalName => Local == null ? "—" : LibrarySyncService.Name(Local);
    public string RemoteName => Remote == null ? "—" : LibrarySyncService.Name(Remote);
    public bool IsDifferent => State != SyncState.Same;

    /// <summary>Colour group for the review list: Same, ToLocal, ToRemote, Conflict.</summary>
    public string Category => State switch
    {
        SyncState.Same => "Same",
        SyncState.RemoteAdded or SyncState.RemoteChanged or SyncState.RemoteDeleted or SyncState.OnlyRemote => "ToLocal",
        SyncState.LocalAdded or SyncState.LocalChanged or SyncState.LocalDeleted or SyncState.OnlyLocal => "ToRemote",
        _ => "Conflict",
    };

    public string StateText => State switch
    {
        SyncState.Same => "Identical",
        SyncState.RemoteAdded => "New on remote",
        SyncState.RemoteChanged => "Changed on remote",
        SyncState.RemoteDeleted => "Deleted on remote",
        SyncState.LocalAdded => "New in local",
        SyncState.LocalChanged => "Changed in local",
        SyncState.LocalDeleted => "Deleted in local",
        SyncState.OnlyLocal => "Only in local",
        SyncState.OnlyRemote => "Only on remote",
        SyncState.Different => "Different",
        _ when Local == null => "Conflict: deleted in local, changed on remote",
        _ when Remote == null => "Conflict: changed in local, deleted on remote",
        _ when Base == null => "Conflict: added on both sides, different",
        _ => "Conflict: changed on both sides",
    };
}

/// <summary>One field (or one connection/channel) of a definition, for showing differences and merging.</summary>
public record DefPart(string Key, string Label, string Text, string Fingerprint, object? Value);

public enum MergeChoice { Undecided, Local, Remote }

/// <summary>One row of the merge window: a part, both versions of it, and which one to keep.</summary>
public class MergeRow : ModelBase
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public DefPart? LocalPart { get; init; }
    public DefPart? RemotePart { get; init; }
    public DefPart? BasePart { get; init; }
    public string LocalText => LocalPart?.Text ?? "(none)";
    public string RemoteText => RemotePart?.Text ?? "(none)";
    public bool IsDifferent => LocalPart?.Fingerprint != RemotePart?.Fingerprint;
    /// <summary>Both sides changed this part since the last sync (or there is no base): the user must choose.</summary>
    public bool IsConflict { get; init; }
    /// <summary>Why the row was (or wasn't) decided automatically.</summary>
    public string Reason { get; init; } = "";

    private MergeChoice _choice;
    public MergeChoice Choice { get => _choice; set => Set(ref _choice, value); }
}

/// <summary>The pure comparison and merge logic. No file access.</summary>
public static class LibrarySyncService
{
    public static string Key(DefKind kind, string id) => $"{kind}:{id}";

    public static string Name(object def) => def switch
    {
        DeviceDefinition d => d.DisplayName,
        HardwareDefinition h => h.DisplayName,
        _ => "?",
    };

    /// <summary>Exact content of a definition, for "are these the same?".</summary>
    public static string? Fingerprint(object? def) => def == null ? null : YamlFiles.ToYaml(def);

    private static List<(string key, DefKind kind, string id, object def)> Entries(DefinitionSet? s) =>
        s == null ? [] :
        s.Devices.Select(d => (Key(DefKind.Device, d.Id), DefKind.Device, d.Id, (object)d))
         .Concat(s.Hardware.Select(h => (Key(DefKind.Hardware, h.Id), DefKind.Hardware, h.Id, (object)h)))
         .ToList();

    /// <summary>
    /// Compares the two libraries item by item. baseFile null = no sync base at all.
    /// remoteWritable false = the other side is only read (comparing with / importing a file).
    /// </summary>
    public static List<SyncItem> Compare(DefinitionSet local, DefinitionSet remote, SyncBaseFile? baseFile, bool remoteWritable)
    {
        var l = Entries(local).GroupBy(e => e.key).ToDictionary(g => g.Key, g => g.First());
        var r = Entries(remote).GroupBy(e => e.key).ToDictionary(g => g.Key, g => g.First());
        var b = Entries(baseFile).GroupBy(e => e.key).ToDictionary(g => g.Key, g => g.First());
        var unsynced = baseFile?.Unsynced.ToHashSet() ?? [];

        // Local order first, then what only the remote has, then what only the base has (deleted on both sides).
        var keys = Entries(local).Concat(Entries(remote)).Concat(Entries(baseFile))
            .Select(e => (e.key, e.kind, e.id)).DistinctBy(e => e.key).ToList();

        var items = new List<SyncItem>();
        foreach (var (key, kind, id) in keys)
        {
            var lv = l.TryGetValue(key, out var le) ? le.def : null;
            var rv = r.TryGetValue(key, out var re) ? re.def : null;
            var bv = b.TryGetValue(key, out var be) ? be.def : null;
            var hasBase = baseFile != null && !unsynced.Contains(key);
            var state = Classify(Fingerprint(lv), Fingerprint(rv), Fingerprint(bv), hasBase);
            if (state == SyncState.Same && lv == null) continue; // gone from both sides: nothing to show

            var item = new SyncItem
            {
                Kind = kind, Id = id, Local = lv, Remote = rv, Base = bv, HasBase = hasBase, State = state,
                Options = OptionsFor(state, lv, rv, remoteWritable),
            };
            item.Action = DefaultAction(state, remoteWritable);
            items.Add(item);
        }
        return items;
    }

    public static SyncState Classify(string? l, string? r, string? b, bool hasBase)
    {
        if (l == r) return SyncState.Same;
        if (!hasBase)
            return l == null ? SyncState.OnlyRemote : r == null ? SyncState.OnlyLocal : SyncState.Different;
        if (l == b)
            return b == null ? SyncState.RemoteAdded : r == null ? SyncState.RemoteDeleted : SyncState.RemoteChanged;
        if (r == b)
            return b == null ? SyncState.LocalAdded : l == null ? SyncState.LocalDeleted : SyncState.LocalChanged;
        return SyncState.Conflict;
    }

    /// <summary>
    /// Pre-selected choice. Additions and changes made on one side only are copied across;
    /// deletions and conflicts start as Ignore, so nothing is removed or overwritten without a click.
    /// Without a sync base we never write to the remote by default.
    /// </summary>
    public static SyncAction DefaultAction(SyncState state, bool remoteWritable) => state switch
    {
        SyncState.RemoteAdded or SyncState.RemoteChanged or SyncState.OnlyRemote => SyncAction.TakeRemote,
        SyncState.LocalAdded or SyncState.LocalChanged when remoteWritable => SyncAction.TakeLocal,
        _ => SyncAction.Ignore,
    };

    private static List<SyncActionOption> OptionsFor(SyncState state, object? l, object? r, bool remoteWritable)
    {
        var list = new List<SyncActionOption> { new(SyncAction.Ignore, state == SyncState.Same ? "—" : "Ignore (decide later)") };
        if (state == SyncState.Same) return list;
        list.Add(new(SyncAction.TakeRemote, r == null ? "Delete from local" : l == null ? "Add to local" : "Update local (use remote)"));
        if (remoteWritable)
            list.Add(new(SyncAction.TakeLocal, l == null ? "Delete from remote" : r == null ? "Add to remote" : "Update remote (use local)"));
        if (l != null && r != null)
            list.Add(new(SyncAction.Merge, remoteWritable ? "Merge… (both sides)" : "Merge… (into local)"));
        return list;
    }

    // ---- Parts: a definition split into fields and connections/channels ----

    /// <summary>
    /// A definition split into the parts a merge works with: each field, each connector, each
    /// connection/channel (as a whole), and the order of the connections/channels.
    /// </summary>
    public static List<DefPart> Parts(object? def)
    {
        if (def is not IDefinition d) return [];

        static DefPart Scalar(string key, string label, string? v) => new(key, label, v ?? "", "s:" + (v ?? ""), v ?? "");
        static string Attrs(Dictionary<string, string> a) => a.Count == 0 ? "" : " · " + string.Join(", ", a.Select(kv => $"{kv.Key}={kv.Value}"));
        static string Extra(string label, string? v) => string.IsNullOrEmpty(v) ? "" : $" · {label}{v}";
        static string Port(IPortDefinition p, string name) =>
            $"{name} · {p.Type}{Attrs(p.Attributes)}{Extra("connector ", p.Connector)}{Extra("pins ", p.Pins)}{Extra("wire ", p.Wire)}{Extra("", p.Notes)}";

        var parts = new List<DefPart>
        {
            Scalar("manufacturer", "Manufacturer", d.Manufacturer),
            Scalar("partNumber", "Part number", d.PartNumber),
            Scalar("description", "Description", d.Description),
            Scalar("category", "Category", d.Category),
            Scalar("orderCode", "Order code", d.OrderCode),
            Scalar("datasheet", "Datasheet", d.Datasheet),
            new("verified", "Verified",
                d.Verified == null ? "(not verified)" : $"by {(d.Verified.By == "" ? "?" : d.Verified.By)} on {d.Verified.Date}",
                "v:" + (d.Verified == null ? "" : YamlFiles.ToYaml(d.Verified)), d.Verified),
            Scalar("notes", "Notes", d.Notes),
        };
        parts.AddRange(d.Connectors.Select(c => new DefPart("connector:" + c.Id, $"Connector '{c.Id}'",
            $"{c.Name}{Extra("", c.Type)}{Extra("", c.Notes)}", YamlFiles.ToYaml(c), c)));

        switch (d)
        {
            case DeviceDefinition dev:
                parts.AddRange(dev.Connections.Select(c => new DefPart("item:" + c.Id, $"Connection '{c.Id}'",
                    Port(c, c.Name) + (c.CurrentDraw_mA is { } mA ? $" · {mA} mA" : "") + Extra("supplied by ", c.SuppliedBy),
                    YamlFiles.ToYaml(c), c)));
                parts.Add(Order("Connection order", dev.Connections.Select(c => c.Id)));
                break;
            case HardwareDefinition hw:
                parts.AddRange(hw.Channels.Select(c => new DefPart("item:" + c.Id, $"Channel '{c.Id}'",
                    Port(c, c.Label) + (c.Shared ? " · shared" : ""),
                    YamlFiles.ToYaml(c), c)));
                parts.Add(Order("Channel order", hw.Channels.Select(c => c.Id)));
                break;
        }
        return parts;

        static DefPart Order(string label, IEnumerable<string> ids)
        {
            var list = ids.ToList();
            var text = string.Join(", ", list);
            return new DefPart("order", label, text, "o:" + text, list);
        }
    }

    /// <summary>
    /// Rows for the merge window. Parts that are equal, or changed on one side only since the
    /// sync base, are decided automatically; the rest are conflicts for the user.
    /// </summary>
    public static List<MergeRow> MergeRows(SyncItem item)
    {
        var lp = Parts(item.Local);
        var rp = Parts(item.Remote).ToDictionary(p => p.Key);
        var bp = Parts(item.Base).ToDictionary(p => p.Key);
        var lpd = lp.ToDictionary(p => p.Key);
        var keys = lp.Select(p => p.Key).Concat(rp.Keys).Distinct()
            .OrderBy(k => k == "order" ? 1 : 0).ToList(); // keep "order" last

        var rows = new List<MergeRow>();
        foreach (var key in keys)
        {
            var l = lpd.GetValueOrDefault(key);
            var r = rp.GetValueOrDefault(key);
            var b = bp.GetValueOrDefault(key);
            var label = (l ?? r)!.Label;
            var useBase = item.HasBase && item.Base != null;

            MergeChoice choice; var conflict = false; string reason;
            if (l?.Fingerprint == r?.Fingerprint) { choice = MergeChoice.Local; reason = "Same on both sides"; }
            else if (useBase && l?.Fingerprint == b?.Fingerprint) { choice = MergeChoice.Remote; reason = "Only changed on the remote"; }
            else if (useBase && r?.Fingerprint == b?.Fingerprint) { choice = MergeChoice.Local; reason = "Only changed locally"; }
            else { choice = MergeChoice.Undecided; conflict = true; reason = useBase ? "Changed on both sides: choose" : "No earlier version to compare: choose"; }

            rows.Add(new MergeRow { Key = key, Label = label, LocalPart = l, RemotePart = r, BasePart = b, IsConflict = conflict, Choice = choice, Reason = reason });
        }
        return rows;
    }

    /// <summary>Builds the merged definition from the chosen side of every row. All rows must be decided.</summary>
    public static object BuildMerged(SyncItem item, IReadOnlyList<MergeRow> rows)
    {
        if (rows.Any(r => r.Choice == MergeChoice.Undecided))
            throw new InvalidOperationException("Every difference must be decided before merging.");

        DefPart? Chosen(MergeRow row) => row.Choice == MergeChoice.Local ? row.LocalPart : row.RemotePart;
        string? Text(string key) => rows.FirstOrDefault(r => r.Key == key) is { } row ? Chosen(row)?.Value as string : null;
        var order = rows.FirstOrDefault(r => r.Key == "order") is { } o ? Chosen(o)?.Value as List<string> ?? [] : [];

        // Connections/channels that survive, in the chosen order; any not in that order go at the end.
        List<T> Items<T>() where T : class => rows
            .Where(r => r.Key.StartsWith("item:"))
            .Select(r => Chosen(r)?.Value as T)
            .OfType<T>()
            .Select((v, i) => (v, i))
            .OrderBy(x => { var idx = order.IndexOf(IdOf(x.v)); return idx < 0 ? int.MaxValue : idx; })
            .ThenBy(x => x.i)
            .Select(x => YamlFiles.Clone(x.v))
            .ToList();

        static string IdOf(object o) => o switch { ConnectionDefinition c => c.Id, ChannelDefinition c => c.Id, _ => "" };
        static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

        IDefinition result = item.Kind == DefKind.Device
            ? new DeviceDefinition { Connections = Items<ConnectionDefinition>() }
            : new HardwareDefinition { Channels = Items<ChannelDefinition>() };
        result.Id = item.Id;
        result.Manufacturer = Text("manufacturer") ?? "";
        result.PartNumber = Text("partNumber") ?? "";
        result.Description = Text("description") ?? "";
        result.Category = NullIfEmpty(Text("category"));
        result.OrderCode = NullIfEmpty(Text("orderCode"));
        result.Datasheet = NullIfEmpty(Text("datasheet"));
        result.Verified = rows.FirstOrDefault(r => r.Key == "verified") is { } v && Chosen(v)?.Value is VerifiedInfo vi ? YamlFiles.Clone(vi) : null;
        result.Notes = NullIfEmpty(Text("notes"));
        result.Connectors = rows.Where(r => r.Key.StartsWith("connector:"))
            .Select(r => Chosen(r)?.Value as ConnectorDefinition).OfType<ConnectorDefinition>()
            .Select(YamlFiles.Clone).ToList();
        return result;
    }

    /// <summary>Replaces, adds (at the end) or removes (value null) one entry. The value is copied.</summary>
    public static void Put(DefinitionSet set, DefKind kind, string id, object? value)
    {
        if (kind == DefKind.Device) PutIn(set.Devices, d => d.Id == id, value as DeviceDefinition);
        else PutIn(set.Hardware, h => h.Id == id, value as HardwareDefinition);

        static void PutIn<T>(List<T> list, Predicate<T> match, T? value) where T : class
        {
            var idx = list.FindIndex(match);
            if (value == null) { if (idx >= 0) list.RemoveAt(idx); return; }
            var copy = YamlFiles.Clone(value);
            if (idx >= 0) list[idx] = copy; else list.Add(copy);
        }
    }

    /// <summary>
    /// The new sync base after applying: every item now in agreement is recorded as agreed;
    /// items left undecided keep whatever base they had, so they show up the same way next time.
    /// finalValue gives the agreed value of a resolved item (null = deleted on both sides).
    /// </summary>
    public static SyncBaseFile NewBase(IEnumerable<SyncItem> items, Func<SyncItem, bool> resolved, Func<SyncItem, object?> finalValue)
    {
        var result = new SyncBaseFile();
        foreach (var item in items)
        {
            object? value;
            if (resolved(item)) value = finalValue(item);
            else if (item.HasBase) value = item.Base;
            else { result.Unsynced.Add(item.Key); continue; }
            if (value != null) Put(result, item.Kind, item.Id, value);
        }
        return result;
    }
}

public enum SyncOpenStatus { Ok, LocalError, RemoteNotFound, RemoteError }

public class SyncOpenResult
{
    public SyncOpenStatus Status { get; init; }
    public LibrarySyncSession? Session { get; init; }
    /// <summary>What went wrong, ready to show to the user.</summary>
    public string Message { get; init; } = "";
    /// <summary>The remote file doesn't exist but its folder does: offer to create it from the local library.</summary>
    public bool CanCreateRemote { get; init; }
}

public enum SyncApplyStatus { Ok, RemoteChangedDuringReview, Error }

public class SyncApplyResult
{
    public SyncApplyStatus Status { get; init; }
    public string Message { get; init; } = "";
    public List<SyncItem> ChangedItems { get; init; } = [];
}

/// <summary>
/// One sync between a local library file and a remote one: reads both, holds the differences
/// and the user's choices, and applies them. Opening never throws; problems come back as messages.
/// </summary>
public class LibrarySyncSession
{
    public string LocalPath { get; }
    public string RemotePath { get; }
    /// <summary>Null when comparing with a file that isn't the sync remote (import): no base is kept.</summary>
    public string? BasePath { get; }
    public bool RemoteWritable { get; }

    public LibraryFile Local { get; private set; } = new();
    public LibraryFile Remote { get; private set; } = new();
    public SyncBaseFile? Base { get; private set; }
    public List<SyncItem> Items { get; private set; } = [];
    public int DifferenceCount => Items.Count(i => i.IsDifferent);

    /// <summary>The remote file's text as it was when compared. Apply() refuses to write if it changed since.</summary>
    private string _remoteText = "";

    private LibrarySyncSession(string localPath, string remotePath, string? basePath, bool remoteWritable)
    {
        LocalPath = localPath; RemotePath = remotePath; BasePath = basePath; RemoteWritable = remoteWritable;
    }

    /// <summary>Sync with the configured remote: two-way, with a sync base.</summary>
    public static SyncOpenResult OpenSync(string localPath, string remotePath, string basePath) =>
        Open(new LibrarySyncSession(localPath, remotePath, basePath, remoteWritable: true));

    /// <summary>Compare with any library file and copy items from it into the local library. The file is not changed.</summary>
    public static SyncOpenResult OpenImport(string localPath, string otherPath) =>
        Open(new LibrarySyncSession(localPath, otherPath, basePath: null, remoteWritable: false));

    private static SyncOpenResult Open(LibrarySyncSession s)
    {
        var error = s.Load(out var status, out var canCreate);
        if (error != null) return new SyncOpenResult { Status = status, Message = error, CanCreateRemote = canCreate };
        s.Items = LibrarySyncService.Compare(s.Local, s.Remote, s.Base, s.RemoteWritable);
        s.RecordAgreedItems();
        return new SyncOpenResult { Status = SyncOpenStatus.Ok, Session = s };
    }

    /// <summary>Reads local, remote and base. Returns an error message, or null when all is well.</summary>
    private string? Load(out SyncOpenStatus status, out bool canCreateRemote)
    {
        status = SyncOpenStatus.Ok; canCreateRemote = false;

        var local = FileService.LoadLibrary(LocalPath);
        if (local.Value == null || local.HasErrors)
        {
            status = SyncOpenStatus.LocalError;
            return "The local library has errors, so it can't be synced:\n" + string.Join("\n", local.Problems.Select(p => p.Message));
        }

        string remoteText;
        try
        {
            if (!File.Exists(RemotePath))
            {
                status = SyncOpenStatus.RemoteNotFound;
                var dir = Path.GetDirectoryName(RemotePath);
                canCreateRemote = RemoteWritable && !string.IsNullOrEmpty(dir) && Directory.Exists(dir);
                return canCreateRemote
                    ? $"There is no library file at {RemotePath} (the folder exists)."
                    : $"The folder isn't reachable or doesn't exist: {dir}";
            }
            remoteText = File.ReadAllText(RemotePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            status = SyncOpenStatus.RemoteNotFound;
            return $"Can't read {RemotePath}: {ex.Message}";
        }

        var remote = FileService.ParseLibrary<LibraryFile>(remoteText, Path.GetFileName(RemotePath));
        if (remote.Value == null || remote.HasErrors)
        {
            status = SyncOpenStatus.RemoteError;
            return $"The remote library ({RemotePath}) has errors:\n" + string.Join("\n", remote.Problems.Select(p => p.Message));
        }

        Local = local.Value;
        Remote = remote.Value;
        _remoteText = remoteText;
        Base = LoadBase();
        return null;
    }

    /// <summary>A missing or unreadable base is not an error: we just compare without one, as on a first sync.</summary>
    private SyncBaseFile? LoadBase()
    {
        if (BasePath == null || !File.Exists(BasePath)) return null;
        try
        {
            var r = FileService.ParseLibrary<SyncBaseFile>(File.ReadAllText(BasePath), "sync base");
            return r.HasErrors ? null : r.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Items that are identical on both sides are agreed: record that in the base (best effort).</summary>
    private void RecordAgreedItems()
    {
        if (BasePath == null) return;
        var newBase = LibrarySyncService.NewBase(Items, i => i.State == SyncState.Same, i => i.Local);
        if (Base != null && YamlFiles.ToYaml(newBase) == YamlFiles.ToYaml(Base)) return;
        try { FileService.SaveLibrary(newBase, BasePath); Base = newBase; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Reads both files again and recompares. Choices are kept for items that didn't change;
    /// items that did change get Ignore and are flagged so the user looks at them again.
    /// </summary>
    public SyncOpenResult Reload()
    {
        var old = Items.ToDictionary(i => i.Key);
        var error = Load(out var status, out var canCreate);
        if (error != null) return new SyncOpenResult { Status = status, Message = error, CanCreateRemote = canCreate };

        Items = LibrarySyncService.Compare(Local, Remote, Base, RemoteWritable);
        foreach (var item in Items)
        {
            if (!old.TryGetValue(item.Key, out var before)) { item.ChangedDuringReview = item.IsDifferent && old.Count > 0; continue; }
            var same = LibrarySyncService.Fingerprint(before.Local) == LibrarySyncService.Fingerprint(item.Local)
                    && LibrarySyncService.Fingerprint(before.Remote) == LibrarySyncService.Fingerprint(item.Remote);
            if (same)
            {
                item.Action = before.Action;
                item.Merged = before.Merged;
                item.ChangedDuringReview = before.ChangedDuringReview;
            }
            else if (item.IsDifferent)
            {
                item.Action = SyncAction.Ignore;
                item.ChangedDuringReview = true;
            }
        }
        RecordAgreedItems();
        return new SyncOpenResult { Status = SyncOpenStatus.Ok, Session = this };
    }

    /// <summary>
    /// Writes the chosen actions. Reads the remote again first: if anyone changed it since the
    /// comparison, nothing is written, the comparison is refreshed, and the changed items come back
    /// for review (usually as conflicts, to merge).
    /// Order of writes: remote, then local, then base. If the remote write fails nothing else is written.
    /// </summary>
    public SyncApplyResult Apply()
    {
        var pendingMerge = Items.FirstOrDefault(i => i.Action == SyncAction.Merge && i.Merged == null);
        if (pendingMerge != null)
            return new SyncApplyResult { Status = SyncApplyStatus.Error, Message = $"'{pendingMerge.LocalName}' is set to Merge but hasn't been merged yet." };

        string nowText;
        try { nowText = File.ReadAllText(RemotePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SyncApplyResult { Status = SyncApplyStatus.Error, Message = $"Can't read the remote library: {ex.Message}\nNothing was changed." };
        }
        if (nowText != _remoteText)
        {
            var r = Reload();
            if (r.Status != SyncOpenStatus.Ok)
                return new SyncApplyResult { Status = SyncApplyStatus.Error, Message = r.Message + "\nNothing was changed." };
            return new SyncApplyResult
            {
                Status = SyncApplyStatus.RemoteChangedDuringReview,
                Message = "Someone changed the remote library while you were reviewing. Nothing was written.\n" +
                          "The comparison has been refreshed; items that changed are marked and need a new decision.",
                ChangedItems = Items.Where(i => i.ChangedDuringReview).ToList(),
            };
        }

        var newLocal = YamlFiles.Clone(Local);
        var newRemote = YamlFiles.Clone(Remote);
        var final = new Dictionary<string, object?>();
        foreach (var item in Items.Where(i => i.IsDifferent && i.Action != SyncAction.Ignore))
        {
            var value = item.Action switch
            {
                SyncAction.TakeRemote => item.Remote,
                SyncAction.TakeLocal => item.Local,
                _ => item.Merged,
            };
            if (item.Action is SyncAction.TakeRemote or SyncAction.Merge)
                LibrarySyncService.Put(newLocal, item.Kind, item.Id, value);
            if (item.Action is SyncAction.TakeLocal || (item.Action is SyncAction.Merge && RemoteWritable))
                LibrarySyncService.Put(newRemote, item.Kind, item.Id, value);
            final[item.Key] = value;
        }

        bool wroteLocal = false, wroteRemote = false;
        if (RemoteWritable && YamlFiles.ToYaml(newRemote) != YamlFiles.ToYaml(Remote))
        {
            try { FileService.SaveLibrary(newRemote, RemotePath); wroteRemote = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new SyncApplyResult { Status = SyncApplyStatus.Error, Message = $"Couldn't write the remote library: {ex.Message}\nNothing was changed." };
            }
        }
        if (YamlFiles.ToYaml(newLocal) != YamlFiles.ToYaml(Local))
        {
            try { FileService.SaveLibrary(newLocal, LocalPath); wroteLocal = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new SyncApplyResult
                {
                    Status = SyncApplyStatus.Error,
                    Message = $"Couldn't write the local library: {ex.Message}" + (wroteRemote ? "\nThe remote library WAS updated. Sync again to bring the local library up to date." : "\nNothing was changed."),
                };
            }
        }
        if (BasePath != null && RemoteWritable)
        {
            var newBase = LibrarySyncService.NewBase(Items, i => !i.IsDifferent || final.ContainsKey(i.Key),
                i => final.TryGetValue(i.Key, out var v) ? v : i.Local);
            try { FileService.SaveLibrary(newBase, BasePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next compare will simply show fewer details */ }
        }

        var applied = final.Count;
        var reload = Reload();
        foreach (var i in Items) i.ChangedDuringReview = false;
        return new SyncApplyResult
        {
            Status = reload.Status == SyncOpenStatus.Ok ? SyncApplyStatus.Ok : SyncApplyStatus.Error,
            Message = $"{applied} item(s) applied. " +
                      string.Join("; ", new[] { wroteLocal ? "Local library updated" : null, wroteRemote ? "Remote library updated" : null }.OfType<string>()) + "." +
                      (reload.Status == SyncOpenStatus.Ok ? "" : "\n" + reload.Message),
        };
    }
}
