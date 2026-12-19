using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

// "Update from library" and "Save to library" (REQUIREMENTS.md §5, §10).
//
// A project keeps its own copy of every definition it uses. This compares those copies with the
// local library and, per definition, either replaces the project's copy with the library's
// (keeping every assignment that still fits) or writes the project's copy into the library.
// Connections/channels are matched by id, which is why ids never change once created.

public enum DefUpdateAction { Skip, UpdateProject, SaveToLibrary }

public record DefUpdateOption(DefUpdateAction Action, string Label)
{
    public override string ToString() => Label;
}

/// <summary>What replacing a project definition with the library's version would do to assignments.</summary>
public record DefUpdateEffects(List<Assignment> Freed, List<Assignment> NowUnverified)
{
    public static readonly DefUpdateEffects None = new([], []);
}

/// <summary>One project definition that differs from the library (or isn't in it).</summary>
public class DefUpdateItem : ModelBase
{
    public DefKind Kind { get; init; }
    public required IDefinition ProjectDef { get; init; }
    public IDefinition? LibraryDef { get; init; }
    /// <summary>Names of the devices / hardware parts in the project that use this definition.</summary>
    public List<string> UsedBy { get; init; } = [];
    public DefUpdateEffects Effects { get; init; } = DefUpdateEffects.None;
    /// <summary>"Dev / Conn on EL1008(1) ch 3" for each assignment in Effects.</summary>
    public List<string> FreedText { get; init; } = [];
    public List<string> UnverifiedText { get; init; } = [];

    public string Id => ProjectDef.Id;
    public string Key => LibrarySyncService.Key(Kind, Id);
    public bool InLibrary => LibraryDef != null;
    public string Name => ProjectDef.DisplayName;
    public string KindText => Kind == DefKind.Device ? "Device" : "Hardware";
    public string UsedByText => UsedBy.Count == 0 ? "not used" : UsedBy.Count.ToString();
    public string StateText => InLibrary ? "Differs from library" : "Not in library";

    public string ImpactText =>
        !InLibrary ? "—"
        : Effects.Freed.Count > 0 ? $"{Effects.Freed.Count} assignment(s) freed"
        : Effects.NowUnverified.Count > 0 ? $"{Effects.NowUnverified.Count} assignment(s) become unverified"
        : "no assignments affected";

    public IReadOnlyList<DefUpdateOption> Options => InLibrary
        ? [new(DefUpdateAction.UpdateProject, "Update project from library"), new(DefUpdateAction.SaveToLibrary, "Save project's version to library"), new(DefUpdateAction.Skip, "Skip")]
        : [new(DefUpdateAction.SaveToLibrary, "Add to library"), new(DefUpdateAction.Skip, "Skip")];

    private DefUpdateAction _action;
    public DefUpdateAction Action
    {
        get => _action;
        // A ComboBox in a recycled grid row can push null/garbage while rows are rebuilt: ignore anything not offered.
        set { if (Options.Any(o => o.Action == value) && Set(ref _action, value)) Raise(nameof(Category)); }
    }

    /// <summary>For row colours: Update, Loss (update that frees assignments), Save, Skip.</summary>
    public string Category => Action switch
    {
        DefUpdateAction.UpdateProject => Effects.Freed.Count > 0 ? "Loss" : "Update",
        DefUpdateAction.SaveToLibrary => "Save",
        _ => "Skip",
    };
}

public record DefUpdateResult(int Updated, List<string> Freed);

public class LibraryUpdateService(ProjectService ps, AssignmentService assign)
{
    private Project Project => ps.Project;

    /// <summary>Every project definition that differs from the library or isn't in it, devices first.</summary>
    public List<DefUpdateItem> Compare(DefinitionSet library)
    {
        var items = new List<DefUpdateItem>();
        foreach (var def in Project.Definitions.Devices)
        {
            var lib = library.Devices.FirstOrDefault(d => d.Id == def.Id);
            if (Same(def, lib)) continue;
            items.Add(Item(DefKind.Device, def, lib, ps.AllDevices().Where(n => n.DefinitionId == def.Id).Select(n => ps.PathText(n))));
        }
        foreach (var def in Project.Definitions.Hardware)
        {
            var lib = library.Hardware.FirstOrDefault(h => h.Id == def.Id);
            if (Same(def, lib)) continue;
            items.Add(Item(DefKind.Hardware, def, lib, Project.Hardware.Where(h => h.DefinitionId == def.Id).Select(h => h.Designation)));
        }
        return items;
    }

    /// <summary>Cheap count for the status bar.</summary>
    public int CountDifferences(DefinitionSet library) =>
        Project.Definitions.Devices.Count(d => !Same(d, library.Devices.FirstOrDefault(l => l.Id == d.Id))) +
        Project.Definitions.Hardware.Count(h => !Same(h, library.Hardware.FirstOrDefault(l => l.Id == h.Id)));

    /// <summary>True if the project's copy differs from the library's (a definition not in the library counts as different).</summary>
    public bool DiffersFromLibrary(IDefinition projectDef, DefinitionSet library) => !Same(projectDef, projectDef switch
    {
        DeviceDefinition d => library.Devices.FirstOrDefault(l => l.Id == d.Id),
        HardwareDefinition h => library.Hardware.FirstOrDefault(l => l.Id == h.Id),
        _ => null,
    });

    private static bool Same(object projectDef, object? libraryDef) =>
        libraryDef != null && LibrarySyncService.Fingerprint(projectDef) == LibrarySyncService.Fingerprint(libraryDef);

    private DefUpdateItem Item(DefKind kind, IDefinition def, IDefinition? lib, IEnumerable<string> users)
    {
        var effects = lib == null ? DefUpdateEffects.None : Effects(lib);
        return new DefUpdateItem
        {
            Kind = kind, ProjectDef = def, LibraryDef = lib, UsedBy = users.ToList(), Effects = effects,
            FreedText = effects.Freed.Select(assign.Describe).ToList(),
            UnverifiedText = effects.NowUnverified.Select(assign.Describe).ToList(),
            Action = lib != null ? DefUpdateAction.UpdateProject : DefUpdateAction.Skip,
        };
    }

    /// <summary>
    /// What replacing the project's definition (same id) with newDef would do, against the project as it is now:
    /// assignments whose connection/channel is gone or no longer compatible are freed; ones that drop from Ok
    /// to Unverified are reported; an exclusive channel left with several assignments keeps only the first.
    /// </summary>
    public DefUpdateEffects Effects(IDefinition newDef)
    {
        var freed = new List<Assignment>();
        var unverified = new List<Assignment>();
        switch (newDef)
        {
            case DeviceDefinition dev:
            {
                var devices = ps.AllDevices().Where(n => n.DefinitionId == dev.Id).Select(n => n.Id).ToHashSet();
                foreach (var a in Project.Assignments.Where(a => devices.Contains(a.DeviceId)))
                {
                    var device = ps.FindNode(a.DeviceId)!;
                    var oldConn = assign.Connection(device, a.ConnectionId);
                    var newConn = dev.Connections.FirstOrDefault(c => c.Id == a.ConnectionId);
                    if (newConn == null) { freed.Add(a); continue; }
                    var now = Check(newConn, a);
                    if (now == null) continue;                                   // target missing: not ours to judge
                    if (now == CompatLevel.Blocked) freed.Add(a);
                    else if (now == CompatLevel.Unverified && oldConn != null && Check(oldConn, a) == CompatLevel.Ok) unverified.Add(a);
                }
                break;
            }
            case HardwareDefinition hw:
            {
                var parts = Project.Hardware.Where(h => h.DefinitionId == hw.Id).Select(h => h.Id).ToHashSet();
                var kept = new List<(Assignment a, ChannelDefinition ch)>();
                foreach (var a in Project.Assignments.Where(a => a.HardwareId != null && parts.Contains(a.HardwareId)))
                {
                    var newCh = hw.Channels.FirstOrDefault(c => c.Id == a.ChannelId);
                    if (newCh == null) { freed.Add(a); continue; }
                    var device = ps.FindNode(a.DeviceId);
                    var conn = device == null ? null : assign.Connection(device, a.ConnectionId);
                    if (conn == null) { kept.Add((a, newCh)); continue; }       // broken already: leave it to validation
                    var now = CompatibilityService.Check(conn, newCh).Level;
                    if (now == CompatLevel.Blocked) { freed.Add(a); continue; }
                    kept.Add((a, newCh));
                    var hwInst = ps.FindHardware(a.HardwareId)!;
                    var oldCh = assign.Channel(hwInst, a.ChannelId ?? "");
                    if (now == CompatLevel.Unverified && oldCh != null && CompatibilityService.Check(conn, oldCh).Level == CompatLevel.Ok)
                        unverified.Add(a);
                }
                // A channel that became exclusive keeps only its first assignment.
                foreach (var g in kept.Where(k => !k.ch.Shared).GroupBy(k => (k.a.HardwareId, k.a.ChannelId)).Where(g => g.Count() > 1))
                    foreach (var (a, _) in g.Skip(1)) { freed.Add(a); unverified.Remove(a); }
                break;
            }
        }
        return new DefUpdateEffects(freed, unverified);
    }

    /// <summary>Compatibility of a (possibly new) connection with the assignment's current target; null if the target is gone.</summary>
    private CompatLevel? Check(ConnectionDefinition conn, Assignment a)
    {
        if (a.IsChannel)
        {
            var hw = ps.FindHardware(a.HardwareId);
            var ch = hw == null ? null : assign.Channel(hw, a.ChannelId ?? "");
            return ch == null ? null : CompatibilityService.Check(conn, ch).Level;
        }
        var bus = ps.FindSupplyBus(a.SupplyBusId);
        return bus == null ? null : CompatibilityService.Check(conn, bus).Level;
    }

    /// <summary>
    /// Replaces the project's copy of each item marked UpdateProject with the library's version, freeing the
    /// assignments that no longer fit. Effects are worked out again at apply time, one item after the other.
    /// </summary>
    public DefUpdateResult Apply(IEnumerable<DefUpdateItem> items)
    {
        var updated = 0;
        var freedText = new List<string>();
        foreach (var item in items.Where(i => i.Action == DefUpdateAction.UpdateProject && i.LibraryDef != null))
        {
            var effects = Effects(item.LibraryDef!);
            freedText.AddRange(effects.Freed.Select(assign.Describe));   // describe before the definition changes
            foreach (var a in effects.Freed) Project.Assignments.Remove(a);
            LibrarySyncService.Put(Project.Definitions, item.Kind, item.Id, item.LibraryDef);
            updated++;
        }
        return new DefUpdateResult(updated, freedText);
    }

    /// <summary>Writes the project's version of each item marked SaveToLibrary into the given library (in memory). Returns how many.</summary>
    public static int SaveToLibrary(DefinitionSet library, IEnumerable<DefUpdateItem> items)
    {
        var n = 0;
        foreach (var item in items.Where(i => i.Action == DefUpdateAction.SaveToLibrary))
        {
            LibrarySyncService.Put(library, item.Kind, item.Id, item.ProjectDef);
            n++;
        }
        return n;
    }

    /// <summary>The project copy vs the library copy, field by field (rows reuse the merge window's MergeRow: Local = project, Remote = library).</summary>
    public static List<MergeRow> Diff(object projectDef, object? libraryDef)
    {
        var p = LibrarySyncService.Parts(projectDef);
        var l = LibrarySyncService.Parts(libraryDef);
        var keys = p.Select(x => x.Key).Concat(l.Select(x => x.Key)).Distinct().ToList();
        return keys.Select(k =>
        {
            var pp = p.FirstOrDefault(x => x.Key == k);
            var lp = l.FirstOrDefault(x => x.Key == k);
            return new MergeRow { Key = k, Label = (pp ?? lp)!.Label, LocalPart = pp, RemotePart = lp };
        }).ToList();
    }
}
