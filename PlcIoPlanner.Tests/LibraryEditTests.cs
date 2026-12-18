using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

/// <summary>Library editor rules, the new definition fields, and "supplied by".</summary>
public class LibraryEditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("plcio-edit-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void New_definitions_get_readable_unique_ids()
    {
        var lib = new LibraryFile();
        var a = LibraryEditService.NewDevice(lib, "Panasonic", "GX-H8A-P", "Sensor");
        var b = LibraryEditService.NewDevice(lib, "Panasonic", "GX H8A P");
        var h = LibraryEditService.NewHardware(lib, "Beckhoff", "EL1809");

        Assert.Equal("panasonic-gx-h8a-p", a.Id);
        Assert.Equal("panasonic-gx-h8a-p-2", b.Id);
        Assert.Equal("beckhoff-el1809", h.Id);
        Assert.Equal("Sensor", a.Category);
    }

    [Fact]
    public void Duplicate_is_independent_unverified_and_placed_after_the_original()
    {
        var lib = YamlFiles.Clone(TestData.Library);
        var orig = lib.Hardware.Single(x => x.Id == "beckhoff-el1008");
        orig.Verified = new VerifiedInfo { By = "TC", Date = "2026-12-18" };

        var copy = (HardwareDefinition)LibraryEditService.Duplicate(lib, orig);
        copy.Channels[0].Label = "changed";

        Assert.Equal("beckhoff-el1008-copy", copy.Id);
        Assert.Null(copy.Verified);
        Assert.Equal(lib.Hardware.IndexOf(orig) + 1, lib.Hardware.IndexOf(copy));
        Assert.Equal("1", orig.Channels[0].Label);
    }

    [Fact]
    public void Channel_generator_makes_numbered_channels_with_attributes()
    {
        var lib = new LibraryFile();
        var h = LibraryEditService.NewHardware(lib, "Beckhoff", "EL1809");
        LibraryEditService.GenerateChannels(h, 16, InterfaceTypes.DigitalInput, 1, new Dictionary<string, string> { ["voltage"] = "24V", ["signalRange"] = " " });

        Assert.Equal(16, h.Channels.Count);
        Assert.Equal("di1", h.Channels[0].Id);
        Assert.Equal("16", h.Channels[15].Label);
        Assert.Equal("24V", h.Channels[3].Attributes["voltage"]);
        Assert.False(h.Channels[0].Attributes.ContainsKey("signalRange"));

        LibraryEditService.GenerateChannels(h, 2, InterfaceTypes.DigitalInput, 1, new Dictionary<string, string>());
        Assert.Equal("di1-2", h.Channels[16].Id); // ids stay unique even if labels repeat
    }

    [Fact]
    public void Removing_things_leaves_no_dangling_references()
    {
        var lib = new LibraryFile();
        var d = LibraryEditService.NewDevice(lib, "Generic", "IOL");
        var x1 = LibraryEditService.AddConnector(d, "X1", "M12 A-coded 4-pin");
        var iol = LibraryEditService.AddConnection(d, "IO-Link", InterfaceTypes.IOLink);
        var sup = LibraryEditService.AddConnection(d, "L+", InterfaceTypes.Supply);
        iol.Connector = sup.Connector = x1.Id;
        sup.SuppliedBy = iol.Id;

        LibraryEditService.RemoveConnection(d, iol);
        LibraryEditService.RemoveConnector(d, x1);

        Assert.Null(sup.SuppliedBy);
        Assert.Null(sup.Connector);
        Assert.Empty(ValidationService.ValidateDefinitions(lib, "test"));
    }

    [Fact]
    public void Checks_flag_errors_and_warnings_on_the_right_definition()
    {
        var lib = new LibraryFile();
        var bad = LibraryEditService.NewDevice(lib, "Acme", "");
        var d = LibraryEditService.NewDevice(lib, "Acme", "VALVE");
        var x1 = LibraryEditService.AddConnector(d, "X1", "M23 12-pin");
        var a = LibraryEditService.AddConnection(d, "Command", InterfaceTypes.AnalogOutput);
        var b = LibraryEditService.AddConnection(d, "Feedback", InterfaceTypes.AnalogInput);
        var s = LibraryEditService.AddConnection(d, "+24V", InterfaceTypes.Supply);
        var untyped = LibraryEditService.AddConnection(d, "Mystery", "");
        a.Connector = b.Connector = x1.Id;
        a.Pins = "D,E";
        b.Pins = "E F";
        s.Attributes["voltage"] = "24 VDC";

        var issues = LibraryEditService.Check(lib);

        Assert.Contains(issues, i => i.Definition == bad && i.Severity == Severity.Error && i.Message.Contains("Part number"));
        Assert.Contains(issues, i => i.Definition == d && i.Severity == Severity.Error && i.Message.Contains("'Mystery' has no type"));
        Assert.Contains(issues, i => i.Definition == d && i.Severity == Severity.Warning && i.Message.Contains("Pin E on X1"));
        Assert.Contains(issues, i => i.Definition == d && i.Message.Contains("'+24V' has no current draw"));
        Assert.Contains(issues, i => i.Definition == d && i.Message.Contains("would compare as '24V'"));
        Assert.DoesNotContain(issues, i => i.Message.Contains("Pin D"));
        _ = untyped;
    }

    [Fact]
    public void Other_attributes_text_round_trips_and_leaves_column_attributes_alone()
    {
        var attrs = new Dictionary<string, string> { ["voltage"] = "24V", ["ip"] = "IP67" };
        Assert.Equal("ip=IP67", LibraryEditService.FormatOtherAttributes(attrs));

        LibraryEditService.SetOtherAttributes(attrs, "range=8mm; bogus; thread = M12 ");
        Assert.Equal("24V", attrs["voltage"]);
        Assert.False(attrs.ContainsKey("ip"));
        Assert.Equal("8mm", attrs["range"]);
        Assert.Equal("M12", attrs["thread"]);
    }

    [Fact]
    public void New_fields_save_and_load_and_old_files_without_them_still_load()
    {
        var lib = new LibraryFile();
        var d = LibraryEditService.NewDevice(lib, "Domin", "S4 Pro", "Valve");
        d.OrderCode = "S4PRO-123";
        d.Datasheet = "https://example.com/s4.pdf";
        d.Verified = new VerifiedInfo { By = "", Date = "2026-12-18" };
        var x1 = LibraryEditService.AddConnector(d, "X1", "M23 12-pin");
        var c = LibraryEditService.AddConnection(d, "Command", InterfaceTypes.AnalogOutput);
        c.Connector = x1.Id; c.Pins = "D,E"; c.Wire = "WH/BN"; c.Notes = "±10V";
        var path = Path.Combine(_dir, "lib.iolib.yaml");
        FileService.SaveLibrary(lib, path);

        var back = FileService.LoadLibrary(path);
        Assert.Empty(back.Problems);
        Assert.Equal(YamlFiles.ToYaml(lib), YamlFiles.ToYaml(back.Value!));

        File.WriteAllText(path, "schemaVersion: 1\ndevices:\n  - id: a\n    partNumber: A\n    connections:\n      - { id: o, name: O, type: DigitalInput }\n");
        var old = FileService.LoadLibrary(path);
        Assert.Empty(old.Problems);
        Assert.Empty(old.Value!.Devices[0].Connectors);
        Assert.Null(old.Value!.Devices[0].Verified);
    }

    [Fact]
    public void Supply_through_io_link_counts_as_supplied_once_the_port_is_assigned()
    {
        var t = new TestData();
        var axis = t.ThreeLevelGroup();
        var sensor = t.Ps.AddDevice(axis, TestData.Dev("generic-iolink-sensor"), "Part present");
        var master = t.Ps.AddHardware(TestData.Hw("beckhoff-el6224"), t.MainCabinet);

        var before = t.Analysis.ConnectionRows(sensor).Single(r => r.Connection.Id == "supply");
        Assert.Equal(ConnStatus.Unsupplied, before.Status);
        Assert.Contains("not assigned", before.Note);

        t.Assign.AssignToChannel(sensor, "iol", master, "p1");
        var rows = t.Analysis.ConnectionRows(sensor);
        Assert.All(rows.Where(r => r.Connection.SuppliedBy != null), r => Assert.Equal(ConnStatus.SuppliedVia, r.Status));
        Assert.DoesNotContain(t.Analysis.Problems(), p => p.Message.Contains("unsupplied"));
        Assert.DoesNotContain(t.Analysis.Counts(), c => c.Type == InterfaceTypes.Supply);
    }

    [Fact]
    public void Merge_handles_connectors_and_the_new_fields()
    {
        var baseDev = new DeviceDefinition
        {
            Id = "v", Manufacturer = "Domin", PartNumber = "S4", Category = "Valve",
            Connectors = [new ConnectorDefinition { Id = "x1", Name = "X1", Type = "M23 12-pin" }],
            Connections = [new ConnectionDefinition { Id = "cmd", Name = "Command", Type = InterfaceTypes.AnalogOutput, Connector = "x1" }],
        };
        var local = YamlFiles.Clone(baseDev);
        local.Verified = new VerifiedInfo { By = "TC", Date = "2026-12-18" };
        var remote = YamlFiles.Clone(baseDev);
        remote.Connectors[0].Type = "M23 19-pin";
        remote.Category = "Servo valve";

        var item = new SyncItem { Kind = DefKind.Device, Id = "v", Local = local, Remote = remote, Base = baseDev, HasBase = true, State = SyncState.Conflict };
        var rows = LibrarySyncService.MergeRows(item);
        Assert.DoesNotContain(rows, r => r.IsConflict); // each side changed different fields
        var merged = (DeviceDefinition)LibrarySyncService.BuildMerged(item, rows);

        Assert.Equal("M23 19-pin", merged.Connectors.Single().Type);
        Assert.Equal("Servo valve", merged.Category);
        Assert.Equal("TC", merged.Verified!.By);
        Assert.Equal("x1", merged.Connections.Single().Connector);
    }

    [Fact]
    public void Editor_rows_ignore_dropdown_resets_but_accept_the_blank_choice()
    {
        var c = new ConnectionDefinition { Id = "supply", Type = InterfaceTypes.Supply, Connector = "x1", SuppliedBy = "iol" };
        var row = new PlcIoPlanner.Views.ConnectionEditRow(c);

        row.Connector = null;   // what WPF sends when a dropdown's list is swapped
        row.SuppliedBy = null;
        Assert.Equal("x1", c.Connector);
        Assert.Equal("iol", c.SuppliedBy);

        row.Connector = "";     // the user picking the blank entry
        row.SuppliedBy = "";
        Assert.Null(c.Connector);
        Assert.Null(c.SuppliedBy);

        row.Voltage = "24 VDC";
        Assert.Equal("24V", c.Attributes["voltage"]);
        row.Voltage = "";
        Assert.False(c.Attributes.ContainsKey("voltage"));
    }

    [Fact]
    public void Voltage_tidying()
    {
        Assert.Equal("24V", AttributeKeys.TidyVoltage(" 24 VDC "));
        Assert.Equal("24V", AttributeKeys.TidyVoltage("24v"));
        Assert.Equal("5V", AttributeKeys.TidyVoltage("5"));
        Assert.Equal("24VAC", AttributeKeys.TidyVoltage("24VAC"));
    }
}
