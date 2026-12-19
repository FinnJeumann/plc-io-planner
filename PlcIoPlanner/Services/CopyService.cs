using PlcIoPlanner.Models;

namespace PlcIoPlanner.Services;

/// <summary>Find/replace applied to names when copying, e.g. "Left" → "Right". Plain, case-sensitive text replace.</summary>
public record NameMap(string Find, string Replace)
{
    public static readonly NameMap None = new("", "");

    public string Apply(string name) => Find.Length == 0 ? name : name.Replace(Find, Replace, StringComparison.Ordinal);

    /// <summary>
    /// A guess from two group names: the words they share at the start and end are dropped,
    /// so "Left Station" / "Right Station" gives Left → Right. None if nothing sensible is left.
    /// </summary>
    public static NameMap Suggest(string from, string to)
    {
        var a = from.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var b = to.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        var suf = 0;
        while (suf < a.Length - pre && suf < b.Length - pre && a[^(suf + 1)] == b[^(suf + 1)]) suf++;
        var find = string.Join(' ', a[pre..(a.Length - suf)]);
        var replace = string.Join(' ', b[pre..(b.Length - suf)]);
        // Names with nothing in common ("Left Station" / "Gripper") give no useful guess.
        return find.Length == 0 || find == replace || pre + suf == 0 ? None : new NameMap(find, replace);
    }
}

public enum CopyChangeKind
{
    /// <summary>In the source, not in the target: added (unassigned).</summary>
    Add,
    /// <summary>In both, but under a different group in the source: moved in the target (assignments kept).</summary>
    Move,
    /// <summary>In both, but the source device uses another definition: the target device is changed to match.</summary>
    ChangeDefinition,
    /// <summary>In the target only, and it was copied from something the source no longer has: removed by default.</summary>
    DeletedInSource,
    /// <summary>In the target only, and never in the source (added there directly): kept unless ticked.</summary>
    OnlyInTarget,
}

/// <summary>One row of the Copy-to preview. Only rows with Apply ticked are carried out.</summary>
public class CopyChange : ModelBase
{
    public required Node TargetRoot { get; init; }
    public required CopyChangeKind Kind { get; init; }
    /// <summary>The source-side node (Add, Move, ChangeDefinition).</summary>
    public Node? Source { get; init; }
    /// <summary>The target-side node (Move, ChangeDefinition, DeletedInSource, OnlyInTarget).</summary>
    public Node? Target { get; init; }
    /// <summary>Where it goes in the target (Add, Move).</summary>
    public Node? NewParent { get; init; }
    /// <summary>Move into a group that this same Copy-to adds: the source-side group (its new copy is the parent).</summary>
    public Node? NewParentInSource { get; init; }
    /// <summary>Add: items inside the added source group that are moved in from the target instead of copied.</summary>
    public IReadOnlySet<Node> MovedIn { get; init; } = new HashSet<Node>();

    private bool _apply;
    public bool Apply { get => _apply; set => Set(ref _apply, value); }

    // Display
    public string TargetText { get; init; } = "";
    public string ItemText { get; init; } = "";
    public string SourceText { get; init; } = "";
    public string Details { get; init; } = "";
    public string ChangeText => Kind switch
    {
        CopyChangeKind.Add => "Add",
        CopyChangeKind.Move => "Move",
        CopyChangeKind.ChangeDefinition => "Change definition",
        CopyChangeKind.DeletedInSource => "Remove (deleted in source)",
        _ => "Only in target",
    };
    /// <summary>Used for row colours.</summary>
    public string Category => Kind switch
    {
        CopyChangeKind.Add => "Add",
        CopyChangeKind.Move or CopyChangeKind.ChangeDefinition => "Change",
        CopyChangeKind.DeletedInSource => "Remove",
        _ => "Keep",
    };

    /// <summary>Identifies "the same row" when the preview is recalculated, so the user's ticks survive.</summary>
    public string Key => $"{TargetRoot.Id}|{Kind}|{Source?.Id}|{Target?.Id}";
}

public record CopyResult(int Added, int Moved, int Changed, int Removed, List<string> Freed);

/// <summary>
/// Duplicate and Copy-to for parts of the machine tree (REQUIREMENTS.md §11).
///
/// Lineage: every node made by Duplicate / Copy-to stores copiedFrom = the ID of the *first* node of its line
/// (the original), so "family" = copiedFrom ?? id. Two nodes with the same family are copies of each other,
/// in any direction, and copies of copies stay in the same family even if the original is deleted.
///
/// Matching (source group vs target group) goes level by level: the children of two matched groups are paired
/// by family (ties broken by name, then order), then leftovers by name (with the find/replace applied).
/// Items in the target that don't pair up are either "deleted in source" (copies whose family no longer exists
/// outside the targets: removed by default) or "only in target" (kept by default).
/// </summary>
public class CopyService(ProjectService ps, AssignmentService assign)
{
    public static string Family(Node n) => n.CopiedFrom ?? n.Id;

    // ---------------------------------------------------------------- Duplicate

    /// <summary>
    /// Deep copy placed right after the original: new IDs, same definitions, no assignments, not reviewed.
    /// Groups record their lineage (copiedFrom); a single duplicated device is just a new device.
    /// If the names come out unchanged, the top node gets " (copy)".
    /// </summary>
    public Node Duplicate(Node node, NameMap map, string? newName = null)
    {
        var copy = Clone(node, map, track: !node.IsDevice);
        if (newName != null) copy.Name = newName;
        else if (copy.Name == node.Name) copy.Name += " (copy)";
        var list = ps.SiblingsOf(node);
        list.Insert(list.IndexOf(node) + 1, copy);
        return copy;
    }

    private static Node Clone(Node src, NameMap map, bool track) => new()
    {
        Id = IdGenerator.New(src.IsDevice ? "d" : "n"),
        Name = map.Apply(src.Name),
        Kind = src.Kind,
        DefinitionId = src.DefinitionId,
        CabinetId = src.CabinetId,
        Notes = src.Notes,
        CopiedFrom = track ? Family(src) : null,
        Children = new(src.Children.Select(c => Clone(c, map, track))),
    };

    // ---------------------------------------------------------------- Copy to: targets

    /// <summary>Null if the target can be updated from the source, else why not.</summary>
    public static string? WhyCantCopyTo(Node source, Node target)
    {
        if (source.IsDevice || target.IsDevice) return "only groups can be copied to groups";
        if (source == target) return "it is the source";
        if (ProjectService.Subtree(source).Contains(target)) return "it is inside the source";
        if (ProjectService.Subtree(target).Contains(source)) return "it contains the source";
        return null;
    }

    /// <summary>Copies of the same original as the source (pre-ticked in the dialog).</summary>
    public static bool IsRelated(Node source, Node target) => Family(source) == Family(target);

    /// <summary>Null if these targets can be updated together, else why not.</summary>
    public static string? WhyCantCopyTo(Node source, IReadOnlyList<Node> targets)
    {
        foreach (var t in targets)
            if (WhyCantCopyTo(source, t) is { } why) return $"'{t.Name}': {why}.";
        foreach (var a in targets)
            foreach (var b in targets)
                if (a != b && ProjectService.Subtree(a).Contains(b))
                    return $"'{b.Name}' is inside '{a.Name}'; choose one of them.";
        return null;
    }

    // ---------------------------------------------------------------- Copy to: plan

    /// <summary>Works out every change for each target. Nothing is modified.</summary>
    public List<CopyChange> Plan(Node source, IReadOnlyList<(Node Target, NameMap Map)> targets)
    {
        if (WhyCantCopyTo(source, targets.Select(t => t.Target).ToList()) is { } why) throw new InvalidOperationException(why);

        var inTargets = targets.SelectMany(t => ProjectService.Subtree(t.Target)).ToHashSet();
        var familiesOutside = ps.AllNodes().Where(n => !inTargets.Contains(n)).Select(Family).ToHashSet();
        var sourceFamilies = ProjectService.Subtree(source).Skip(1).Select(Family).ToHashSet();

        var changes = new List<CopyChange>();
        foreach (var (target, map) in targets)
            changes.AddRange(PlanOne(source, target, map, familiesOutside, sourceFamilies));
        return changes;
    }

    /// <summary>A source item to add under a target group, minus anything inside it that is moved in instead.</summary>
    private sealed record PendingAdd(Node Src, Node Parent, HashSet<Node> MovedIn);

    private sealed record PendingMove(Node Src, Node Tgt, Node? Parent, Node? ParentInSource, PendingAdd? Into);

    private List<CopyChange> PlanOne(Node source, Node target, NameMap map, HashSet<string> familiesOutside, HashSet<string> sourceFamilies)
    {
        var changes = new List<CopyChange>();
        var adds = new List<PendingAdd>();
        var moves = new List<PendingMove>();
        var orphans = new List<Node>();               // target items with no partner (top-most only)
        var moved = new HashSet<Node>();              // target items moved, and everything inside them
        var queue = new Queue<(Node S, Node T)>();
        queue.Enqueue((source, target));

        while (true)
        {
            while (queue.TryDequeue(out var pair))
            {
                var matches = MatchChildren(pair.S, pair.T, map);
                foreach (var sc in pair.S.Children)
                {
                    if (matches.TryGetValue(sc, out var tc)) Compare(sc, tc);
                    else adds.Add(new PendingAdd(sc, pair.T, []));
                }
                orphans.AddRange(pair.T.Children.Where(tc => !matches.ContainsValue(tc) && !moved.Contains(tc)));
            }

            // An item that is "added" in one place and "orphaned" in another, with the same family, was moved in the
            // source: move it in the target too, so it keeps its assignments. This looks inside orphaned groups
            // (a device moved out of a deleted group) and inside added groups (a device moved into a new group).
            var candidates = orphans.SelectMany(ProjectService.Subtree).Where(n => !moved.Contains(n)).ToList();
            var found = false;
            foreach (var add in adds.ToList())
            {
                var stack = new Stack<Node>([add.Src]);
                while (stack.TryPop(out var d))
                {
                    var same = candidates.Where(c => c.Kind == d.Kind && Family(c) == Family(d)).ToList();
                    if (same.Count != 1 || ProjectService.Subtree(same[0]).Contains(add.Parent))
                    {
                        foreach (var child in d.Children.Reverse()) stack.Push(child);
                        continue;
                    }
                    var node = same[0];
                    if (d == add.Src)
                    {
                        adds.Remove(add);
                        moves.Add(new PendingMove(d, node, add.Parent, null, null));
                    }
                    else
                    {
                        add.MovedIn.Add(d);
                        moves.Add(new PendingMove(d, node, null, ps.FindParent(d), add));
                    }
                    orphans.Remove(node);
                    foreach (var n in ProjectService.Subtree(node)) { moved.Add(n); candidates.Remove(n); }
                    Compare(d, node);
                    found = true;
                    if (d == add.Src) break;
                }
            }
            if (!found) break;
        }

        foreach (var m in moves)
        {
            var to = m.Into == null
                ? RelPath(target, m.Parent!, includeSelf: true)
                : Join(RelPath(target, m.Into.Parent, includeSelf: true),
                       string.Join(" / ", ps.PathTo(m.ParentInSource!).SkipWhile(n => n != m.Into.Src).Select(n => map.Apply(n.Name))));
            changes.Add(Row(source, CopyChangeKind.Move, target, map, m.Src, m.Tgt, m.Parent, apply: true,
                $"from {(RelPath(target, m.Tgt, includeSelf: false) is { Length: > 0 } p ? p : target.Name)} " +
                $"to {(to.Length > 0 ? to : target.Name)}{(m.Into != null ? " (added by this copy)" : "")}; assignments kept",
                parentInSource: m.ParentInSource));
        }

        foreach (var add in adds)
        {
            var devices = ProjectService.Subtree(add.Src).Count(n => n.IsDevice && !add.MovedIn.Any(m => ProjectService.Subtree(m).Contains(n)));
            changes.Add(Row(source, CopyChangeKind.Add, target, map, add.Src, null, add.Parent, apply: true,
                add.Src.IsDevice ? $"{PartNumber(add.Src)}, unassigned"
                    : $"group with {devices} new device(s), unassigned" +
                      (add.MovedIn.Count > 0 ? $"; {add.MovedIn.Count} existing item(s) moved into it (see Move rows)" : ""),
                movedIn: add.MovedIn));
        }

        foreach (var node in orphans)
        {
            var freed = FreedIfRemoved(node, moved);
            var freedText = freed.Count == 0 ? "no assignments" : $"{freed.Count} assignment(s) freed: {string.Join("; ", freed)}";
            var deleted = node.CopiedFrom != null && (!familiesOutside.Contains(Family(node)) || sourceFamilies.Contains(Family(node)));
            changes.Add(deleted
                ? Row(source, CopyChangeKind.DeletedInSource, target, map, null, node, null, apply: true,
                      $"copied from an item that is no longer in the source; {freedText}")
                : Row(source, CopyChangeKind.OnlyInTarget, target, map, null, node, null, apply: false,
                      $"not in the source; kept unless ticked (tick to remove: {freedText})"));
        }
        return changes;

        void Compare(Node s, Node t)
        {
            if (!s.IsDevice) { queue.Enqueue((s, t)); return; }
            if (s.DefinitionId == t.DefinitionId) return;
            var newDef = ps.DeviceDef(s.DefinitionId);
            if (newDef == null) return;   // source definition missing: nothing sensible to copy
            var freed = assign.WouldFree(t, newDef).Select(assign.Describe).ToList();
            changes.Add(Row(source, CopyChangeKind.ChangeDefinition, target, map, s, t, null, apply: true,
                $"{PartNumber(t)} → {PartNumber(s)}; " +
                (freed.Count == 0 ? "all assignments kept" : $"{freed.Count} assignment(s) freed: {string.Join("; ", freed)}")));
        }
    }

    /// <summary>Pairs the children of two matched groups: by family first, then by name.</summary>
    private static Dictionary<Node, Node> MatchChildren(Node s, Node t, NameMap map)
    {
        var result = new Dictionary<Node, Node>();
        var free = t.Children.ToList();

        foreach (var sc in s.Children)
        {
            var same = free.Where(tc => tc.Kind == sc.Kind && Family(tc) == Family(sc)).ToList();
            if (same.Count == 0) continue;
            var pick = same.FirstOrDefault(tc => tc.Name == map.Apply(sc.Name)) ?? same.FirstOrDefault(tc => tc.Name == sc.Name) ?? same[0];
            result[sc] = pick;
            free.Remove(pick);
        }

        // Hand-built copies have no lineage: fall back to names. Only items without a family partner here take part.
        var sourceFamilies = s.Children.Select(Family).ToHashSet();
        foreach (var sc in s.Children.Where(sc => !result.ContainsKey(sc)))
        {
            var pick = free.FirstOrDefault(tc => tc.Kind == sc.Kind && !sourceFamilies.Contains(Family(tc)) && tc.Name == map.Apply(sc.Name))
                    ?? free.FirstOrDefault(tc => tc.Kind == sc.Kind && !sourceFamilies.Contains(Family(tc)) && tc.Name == sc.Name);
            if (pick == null) continue;
            result[sc] = pick;
            free.Remove(pick);
        }
        return result;
    }

    private CopyChange Row(Node sourceRoot, CopyChangeKind kind, Node targetRoot, NameMap map, Node? src, Node? tgt, Node? parent, bool apply, string details,
                           Node? parentInSource = null, IReadOnlySet<Node>? movedIn = null) => new()
    {
        TargetRoot = targetRoot, Kind = kind, Source = src, Target = tgt, NewParent = parent, Apply = apply,
        NewParentInSource = parentInSource, MovedIn = movedIn ?? new HashSet<Node>(),
        TargetText = targetRoot.Name,
        ItemText = kind == CopyChangeKind.Add
            ? Join(RelPath(targetRoot, parent!, includeSelf: true), map.Apply(src!.Name))
            : RelPath(targetRoot, tgt!, includeSelf: true),
        SourceText = src == null ? "" : RelPath(sourceRoot, src, includeSelf: true),
        Details = details,
    };

    private string PartNumber(Node device) => ps.DeviceDef(device.DefinitionId)?.PartNumber ?? device.DefinitionId ?? "?";

    /// <summary>Assignments lost by deleting a node, not counting anything that is moved out of it first.</summary>
    private List<string> FreedIfRemoved(Node node, IReadOnlySet<Node>? movedOut = null)
    {
        var keep = movedOut?.SelectMany(ProjectService.Subtree).ToHashSet() ?? [];
        var ids = ProjectService.Subtree(node).Where(n => n.IsDevice && !keep.Contains(n)).Select(n => n.Id).ToHashSet();
        return ps.Project.Assignments.Where(a => ids.Contains(a.DeviceId)).Select(assign.Describe).ToList();
    }

    /// <summary>Path below <paramref name="root"/> (the root itself left out); with root null, the full path.</summary>
    private string RelPath(Node? root, Node node, bool includeSelf = true)
    {
        var path = ps.PathTo(node);
        if (root != null) path = path.SkipWhile(n => n != root).Skip(1).ToList();
        if (!includeSelf && path.Count > 0) path.RemoveAt(path.Count - 1);
        return string.Join(" / ", path.Select(n => n.Name));
    }

    private static string Join(string path, string name) => path.Length == 0 ? name : $"{path} / {name}";

    // ---------------------------------------------------------------- Copy to: apply

    /// <summary>
    /// Carries out the ticked rows: additions, moves, definition changes, then removals (moves come before removals so
    /// an item moved out of a removed group survives); then puts each target's items in the source's order.
    /// Untouched items keep their names, notes, cabinets and assignments.
    /// </summary>
    public CopyResult Apply(Node source, IReadOnlyList<(Node Target, NameMap Map)> targets, IEnumerable<CopyChange> changes)
    {
        var ticked = changes.Where(c => c.Apply).ToList();
        var freed = new List<string>();
        int added = 0, moved = 0, changed = 0, removed = 0;
        // Per target: source group -> the group created for it, so items can be moved into new groups.
        var created = new Dictionary<(Node Target, Node Source), Node>();

        foreach (var c in ticked.Where(c => c.Kind == CopyChangeKind.Add))
        {
            var map = targets.First(t => t.Target == c.TargetRoot).Map;
            c.NewParent!.Children.Add(CloneNew(c.Source!, c));
            added++;

            Node CloneNew(Node src, CopyChange row)
            {
                var copy = Clone(src, map, track: true);
                copy.Children.Clear();
                foreach (var child in src.Children.Where(ch => !row.MovedIn.Contains(ch)))
                    copy.Children.Add(CloneNew(child, row));
                created[(row.TargetRoot, src)] = copy;
                return copy;
            }
        }
        foreach (var c in ticked.Where(c => c.Kind == CopyChangeKind.Move))
        {
            var parent = c.NewParent
                         ?? (c.NewParentInSource != null ? created.GetValueOrDefault((c.TargetRoot, c.NewParentInSource)) : null);
            if (parent == null) continue;   // the group it was to go into wasn't added (its row was unticked)
            ps.MoveNode(c.Target!, parent);
            moved++;
        }
        foreach (var c in ticked.Where(c => c.Kind == CopyChangeKind.ChangeDefinition))
        {
            if (ps.DeviceDef(c.Source!.DefinitionId) is not { } def) continue;
            freed.AddRange(assign.WouldFree(c.Target!, def).Select(assign.Describe));
            assign.ChangeDefinition(c.Target!, def);
            changed++;
        }
        foreach (var c in ticked.Where(c => c.Kind is CopyChangeKind.DeletedInSource or CopyChangeKind.OnlyInTarget))
        {
            freed.AddRange(FreedIfRemoved(c.Target!));
            ps.DeleteNode(c.Target!);
            removed++;
        }

        foreach (var (target, map) in targets)
            Tidy(source, target, map);

        return new CopyResult(added, moved, changed, removed, freed);
    }

    /// <summary>Puts the target's items in the source's order (items only in the target stay next to their old neighbour)
    /// and records lineage on items that were matched by name, so they match by family next time.</summary>
    private void Tidy(Node s, Node t, NameMap map)
    {
        var matches = MatchChildren(s, t, map);
        foreach (var (sc, tc) in matches)
        {
            if (Family(sc) != Family(tc) && tc.CopiedFrom == null && !ps.AllNodes().Any(n => n.CopiedFrom == tc.Id))
                tc.CopiedFrom = Family(sc);
            if (!sc.IsDevice) Tidy(sc, tc, map);
        }

        var old = t.Children.ToList();
        var order = s.Children.Where(matches.ContainsKey).Select(sc => matches[sc]).ToList();
        foreach (var extra in old.Where(n => !order.Contains(n)))
        {
            var i = old.IndexOf(extra);
            var at = i == 0 ? 0 : order.IndexOf(old[i - 1]) + 1;
            order.Insert(at, extra);
        }
        for (var i = 0; i < order.Count; i++)
        {
            var from = t.Children.IndexOf(order[i]);
            if (from != i) t.Children.Move(from, i);
        }
    }
}
