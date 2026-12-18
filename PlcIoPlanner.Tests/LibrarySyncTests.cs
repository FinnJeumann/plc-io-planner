using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

/// <summary>Local/remote library sync: three-way compare, choices, merge, and the "remote changed while reviewing" guard.</summary>
public class LibrarySyncTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("plcio-sync-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string LocalPath => Path.Combine(_dir, "local.iolib.yaml");
    private string RemotePath => Path.Combine(_dir, "remote", "shared.iolib.yaml");
    private string BasePath => Path.Combine(_dir, "sync-base.iolib.yaml");

    private static LibraryFile Lib(params object[] defs) => new()
    {
        Devices = defs.OfType<DeviceDefinition>().Select(YamlFiles.Clone).ToList(),
        Hardware = defs.OfType<HardwareDefinition>().Select(YamlFiles.Clone).ToList(),
    };

    private static DeviceDefinition Dev(string id, string desc = "sensor", params (string id, string type)[] conns) => new()
    {
        Id = id, Manufacturer = "Acme", PartNumber = id.ToUpper(), Description = desc,
        Connections = conns.Length == 0
            ? [new ConnectionDefinition { Id = "out", Name = "Signal", Type = InterfaceTypes.DigitalInput }]
            : conns.Select(c => new ConnectionDefinition { Id = c.id, Name = c.id, Type = c.type }).ToList(),
    };

    private void Write(LibraryFile local, LibraryFile remote)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RemotePath)!);
        FileService.SaveLibrary(local, LocalPath);
        FileService.SaveLibrary(remote, RemotePath);
    }

    private LibrarySyncSession Open()
    {
        var r = LibrarySyncSession.OpenSync(LocalPath, RemotePath, BasePath);
        Assert.True(r.Status == SyncOpenStatus.Ok, r.Message);
        return r.Session!;
    }

    private SyncItem Item(LibrarySyncSession s, string id) => s.Items.Single(i => i.Id == id);
    private static LibraryFile Read(string path) => FileService.LoadLibrary(path).Value!;

    [Fact]
    public void First_sync_without_base_only_pulls_by_default_and_never_pushes()
    {
        Write(Lib(Dev("a"), Dev("mine")), Lib(Dev("a"), Dev("theirs")));
        var s = Open();

        Assert.Equal(SyncState.Same, Item(s, "a").State);
        Assert.Equal(SyncState.OnlyLocal, Item(s, "mine").State);
        Assert.Equal(SyncAction.Ignore, Item(s, "mine").Action);
        Assert.Equal(SyncState.OnlyRemote, Item(s, "theirs").State);
        Assert.Equal(SyncAction.TakeRemote, Item(s, "theirs").Action);
    }

    [Fact]
    public void With_a_base_the_side_that_changed_is_identified()
    {
        Write(Lib(Dev("a"), Dev("b"), Dev("c")), Lib(Dev("a"), Dev("b"), Dev("c")));
        Open(); // identical: records the base

        // Remote: b changed, c deleted, d added. Local: a changed.
        FileService.SaveLibrary(Lib(Dev("a", "LOCAL EDIT"), Dev("b"), Dev("c")), LocalPath);
        FileService.SaveLibrary(Lib(Dev("a"), Dev("b", "remote edit"), Dev("d")), RemotePath);
        var s = Open();

        Assert.Equal(SyncState.LocalChanged, Item(s, "a").State);
        Assert.Equal(SyncAction.TakeLocal, Item(s, "a").Action);
        Assert.Equal(SyncState.RemoteChanged, Item(s, "b").State);
        Assert.Equal(SyncAction.TakeRemote, Item(s, "b").Action);
        Assert.Equal(SyncState.RemoteDeleted, Item(s, "c").State);
        Assert.Equal(SyncAction.Ignore, Item(s, "c").Action); // deletions need an explicit click
        Assert.Equal(SyncState.RemoteAdded, Item(s, "d").State);
    }

    [Fact]
    public void Apply_writes_both_sides_and_afterwards_everything_is_in_sync()
    {
        Write(Lib(Dev("a"), Dev("c")), Lib(Dev("a"), Dev("c")));
        Open();
        FileService.SaveLibrary(Lib(Dev("a", "local edit"), Dev("c")), LocalPath);
        FileService.SaveLibrary(Lib(Dev("a"), Dev("d")), RemotePath);

        var s = Open();
        Item(s, "c").Action = SyncAction.TakeRemote; // accept the remote deletion
        var result = s.Apply();

        Assert.Equal(SyncApplyStatus.Ok, result.Status);
        Assert.Equal(0, s.DifferenceCount);
        var local = Read(LocalPath);
        var remote = Read(RemotePath);
        Assert.Equal(["a", "d"], local.Devices.Select(d => d.Id));
        Assert.Equal("local edit", remote.Devices.Single(d => d.Id == "a").Description);
        Assert.Equal(0, Open().DifferenceCount);
    }

    [Fact]
    public void Ignored_items_stay_pending_with_the_same_state_next_time()
    {
        Write(Lib(Dev("a")), Lib(Dev("a")));
        Open();
        FileService.SaveLibrary(Lib(Dev("a", "remote edit")), RemotePath);

        var s = Open();
        Item(s, "a").Action = SyncAction.Ignore;
        s.Apply();

        var again = Open();
        Assert.Equal(SyncState.RemoteChanged, Item(again, "a").State);
        Assert.Equal("sensor", Read(LocalPath).Devices[0].Description);
    }

    [Fact]
    public void Item_ignored_on_first_sync_is_not_later_mistaken_for_a_local_addition()
    {
        Write(Lib(Dev("mine")), Lib());
        var s = Open();
        s.Apply(); // "mine" left as Ignore

        var again = Open();
        Assert.Equal(SyncState.OnlyLocal, Item(again, "mine").State);
        Assert.Equal(SyncAction.Ignore, Item(again, "mine").Action);
    }

    [Fact]
    public void Remote_change_during_review_blocks_the_write_and_flags_the_item()
    {
        Write(Lib(Dev("a")), Lib(Dev("a")));
        Open();
        FileService.SaveLibrary(Lib(Dev("a", "my edit")), LocalPath);

        var s = Open();
        Assert.Equal(SyncAction.TakeLocal, Item(s, "a").Action);

        // A colleague saves a different edit of the same device before we press Apply.
        FileService.SaveLibrary(Lib(Dev("a", "colleague edit")), RemotePath);
        var result = s.Apply();

        Assert.Equal(SyncApplyStatus.RemoteChangedDuringReview, result.Status);
        Assert.Equal("colleague edit", Read(RemotePath).Devices[0].Description); // not overwritten
        var a = Item(s, "a");
        Assert.True(a.ChangedDuringReview);
        Assert.Equal(SyncState.Conflict, a.State);
        Assert.Equal(SyncAction.Ignore, a.Action);
    }

    [Fact]
    public void Merge_takes_one_sided_changes_automatically_and_asks_about_real_conflicts()
    {
        var baseDev = Dev("m", "orig", ("sig", InterfaceTypes.DigitalInput), ("pwr", InterfaceTypes.Supply));
        Write(Lib(baseDev), Lib(baseDev));
        Open();

        // Local: changed the description and the signal type. Remote: changed the description and added a connection.
        var local = Dev("m", "local desc", ("sig", InterfaceTypes.DigitalInputNPN), ("pwr", InterfaceTypes.Supply));
        var remote = Dev("m", "remote desc", ("sig", InterfaceTypes.DigitalInput), ("pwr", InterfaceTypes.Supply), ("com", InterfaceTypes.Common));
        FileService.SaveLibrary(Lib(local), LocalPath);
        FileService.SaveLibrary(Lib(remote), RemotePath);

        var s = Open();
        var item = Item(s, "m");
        Assert.Equal(SyncState.Conflict, item.State);

        var rows = LibrarySyncService.MergeRows(item);
        var desc = rows.Single(r => r.Key == "description");
        Assert.True(desc.IsConflict);
        Assert.Equal(MergeChoice.Undecided, desc.Choice);
        Assert.Equal(MergeChoice.Local, rows.Single(r => r.Key == "item:sig").Choice);   // only local changed it
        Assert.Equal(MergeChoice.Remote, rows.Single(r => r.Key == "item:com").Choice);  // only remote added it
        Assert.Equal(MergeChoice.Remote, rows.Single(r => r.Key == "order").Choice);

        Assert.Throws<InvalidOperationException>(() => LibrarySyncService.BuildMerged(item, rows));
        desc.Choice = MergeChoice.Remote;
        var merged = (DeviceDefinition)LibrarySyncService.BuildMerged(item, rows);

        Assert.Equal("remote desc", merged.Description);
        Assert.Equal(["sig", "pwr", "com"], merged.Connections.Select(c => c.Id));
        Assert.Equal(InterfaceTypes.DigitalInputNPN, merged.Connections[0].Type);

        item.Merged = merged;
        item.Action = SyncAction.Merge;
        Assert.Equal(SyncApplyStatus.Ok, s.Apply().Status);
        Assert.Equal(YamlFiles.ToYaml(Read(LocalPath)), YamlFiles.ToYaml(Read(RemotePath)));
    }

    [Fact]
    public void Missing_remote_file_in_existing_folder_offers_to_create_it()
    {
        FileService.SaveLibrary(Lib(Dev("a")), LocalPath);
        Directory.CreateDirectory(Path.GetDirectoryName(RemotePath)!);

        var r = LibrarySyncSession.OpenSync(LocalPath, RemotePath, BasePath);
        Assert.Equal(SyncOpenStatus.RemoteNotFound, r.Status);
        Assert.True(r.CanCreateRemote);

        var unreachable = LibrarySyncSession.OpenSync(LocalPath, Path.Combine(_dir, "nope", "x.iolib.yaml"), BasePath);
        Assert.Equal(SyncOpenStatus.RemoteNotFound, unreachable.Status);
        Assert.False(unreachable.CanCreateRemote);
    }

    [Fact]
    public void Broken_remote_file_is_reported_with_a_line_number_and_nothing_is_written()
    {
        Write(Lib(Dev("a")), Lib());
        File.WriteAllText(RemotePath, "devices:\n  - id: x\n    bogusKey: 1\n");
        var localBefore = File.ReadAllText(LocalPath);

        var r = LibrarySyncSession.OpenSync(LocalPath, RemotePath, BasePath);

        Assert.Equal(SyncOpenStatus.RemoteError, r.Status);
        Assert.Contains("Line 3", r.Message);
        Assert.Equal(localBefore, File.ReadAllText(LocalPath));
    }

    [Fact]
    public void Import_from_a_file_never_writes_that_file()
    {
        var other = Path.Combine(_dir, "colleague.iolib.yaml");
        FileService.SaveLibrary(Lib(Dev("a")), LocalPath);
        FileService.SaveLibrary(Lib(Dev("b")), other);
        var otherBefore = File.ReadAllText(other);

        var s = LibrarySyncSession.OpenImport(LocalPath, other).Session!;
        Assert.DoesNotContain(Item(s, "a").Options, o => o.Action == SyncAction.TakeLocal);
        Assert.Equal(SyncAction.TakeRemote, Item(s, "b").Action);
        s.Apply();

        Assert.Equal(["a", "b"], Read(LocalPath).Devices.Select(d => d.Id));
        Assert.Equal(otherBefore, File.ReadAllText(other));
        Assert.False(File.Exists(BasePath));
    }

    [Fact]
    public void Data_folder_is_created_next_to_the_app_and_seeded_from_the_sample()
    {
        var root = Path.Combine(_dir, "app");
        Directory.CreateDirectory(Path.Combine(root, "Library"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Library", "sample.iolib.yaml"), Path.Combine(root, "Library", "sample.iolib.yaml"));
        var paths = new AppPaths(root);

        Assert.Empty(paths.EnsureDataFolder());
        Assert.True(File.Exists(paths.LibraryPath));
        Assert.True(Directory.Exists(paths.ProjectsDir));
        Assert.Equal(Path.Combine("Data", "Projects"), paths.ToStored(paths.ProjectsDir));
        Assert.Equal(paths.ProjectsDir, paths.FromStored(paths.ToStored(paths.ProjectsDir)));
        Assert.Equal(@"\\server\share\lib", paths.ToStored(@"\\server\share\lib"));
    }

    [Fact]
    public void Broken_settings_file_gives_defaults_and_a_warning()
    {
        var path = Path.Combine(_dir, "settings.yaml");
        File.WriteAllText(path, "remoteLibraryPath: [oops\n");
        var r = FileService.LoadSettings(path);
        Assert.NotNull(r.Value);
        Assert.Equal("", r.Value!.RemoteLibraryPath);
        Assert.Single(r.Problems);

        FileService.SaveSettings(new AppSettings { RemoteLibraryPath = @"\\srv\lib.iolib.yaml" }, path);
        Assert.Equal(@"\\srv\lib.iolib.yaml", FileService.LoadSettings(path).Value!.RemoteLibraryPath);
    }
}
