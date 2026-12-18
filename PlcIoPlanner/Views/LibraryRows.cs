using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Views;

// Thin wrappers that let the library editor's grids edit definitions directly.
// They hold no data of their own: every getter/setter reads/writes the wrapped definition,
// so "save" is simply writing the library. They exist because the attributes are a
// dictionary (shown as separate columns here) and because some cells depend on the type.

/// <summary>A connection or channel row: type, the four attribute columns, connector/pins/wire/notes.</summary>
public abstract class PortRow(IPortDefinition port) : ModelBase
{
    public IPortDefinition Port { get; } = port;
    public string Id => Port.Id;

    public string Type
    {
        get => Port.Type;
        set
        {
            Port.Type = (value ?? "").Trim();
            // Which cells are enabled depends on the type.
            foreach (var n in new[] { nameof(Type), nameof(VoltageEnabled), nameof(SignalRangeEnabled), nameof(MotorTypeEnabled), nameof(FeedbackEnabled), nameof(SuppliedByEnabled), nameof(CurrentDrawEnabled) })
                Raise(n);
        }
    }

    public string Voltage { get => Attr(AttributeKeys.Voltage); set { SetAttr(AttributeKeys.Voltage, value == null ? null : AttributeKeys.TidyVoltage(value)); Raise(nameof(Voltage)); } }
    public string SignalRange { get => Attr(AttributeKeys.SignalRange); set => SetAttr(AttributeKeys.SignalRange, value); }
    public string MotorType { get => Attr(AttributeKeys.MotorType); set => SetAttr(AttributeKeys.MotorType, value); }
    public string Feedback { get => Attr(AttributeKeys.Feedback); set => SetAttr(AttributeKeys.Feedback, value); }

    // A column is enabled when it applies to the type, or already has a value (so it can be cleared).
    public bool VoltageEnabled => Enabled(AttributeKeys.Voltage);
    public bool SignalRangeEnabled => Enabled(AttributeKeys.SignalRange);
    public bool MotorTypeEnabled => Enabled(AttributeKeys.MotorType);
    public bool FeedbackEnabled => Enabled(AttributeKeys.Feedback);
    public virtual bool SuppliedByEnabled => false;
    public virtual bool CurrentDrawEnabled => false;

    /// <summary>Attributes without their own column, as "key=value; key=value".</summary>
    public string OtherAttributes
    {
        get => LibraryEditService.FormatOtherAttributes(Port.Attributes);
        set { LibraryEditService.SetOtherAttributes(Port.Attributes, value ?? ""); Raise(nameof(OtherAttributes)); }
    }

    /// <summary>
    /// Connector id, or "" for none (the dropdown's blank entry). A null comes from WPF resetting the
    /// dropdown (e.g. its list was replaced), not from the user, so it is ignored.
    /// </summary>
    public string? Connector { get => Port.Connector ?? ""; set { if (value != null) Port.Connector = LibraryEditService.NullIfBlank(value); } }
    public string Pins { get => Port.Pins ?? ""; set => Port.Pins = LibraryEditService.NullIfBlank(value); }
    public string Wire { get => Port.Wire ?? ""; set => Port.Wire = LibraryEditService.NullIfBlank(value); }
    public string Notes { get => Port.Notes ?? ""; set => Port.Notes = LibraryEditService.NullIfBlank(value); }

    private string Attr(string key) => Port.Attributes.GetValueOrDefault(key) ?? "";
    private void SetAttr(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) Port.Attributes.Remove(key);
        else Port.Attributes[key] = value.Trim();
    }
    private bool Enabled(string key) => AttributeKeys.AppliesTo(key, Port.Type) || Attr(key) != "";
}

public class ConnectionEditRow(ConnectionDefinition c) : PortRow(c)
{
    public ConnectionDefinition Connection { get; } = c;
    public string Name { get => Connection.Name; set => Connection.Name = (value ?? "").Trim(); }

    /// <summary>Text so the cell can be blank; anything that isn't a number clears it.</summary>
    public string CurrentDraw
    {
        get => Connection.CurrentDraw_mA?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        set
        {
            Connection.CurrentDraw_mA = double.TryParse((value ?? "").Replace("mA", "").Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var mA) ? mA : null;
            Raise(nameof(CurrentDraw));
        }
    }

    /// <summary>Id of the connection that supplies this one, or "". Null (a WPF dropdown reset) is ignored, as for Connector.</summary>
    public string? SuppliedBy { get => Connection.SuppliedBy ?? ""; set { if (value != null) Connection.SuppliedBy = LibraryEditService.NullIfBlank(value); } }

    public override bool SuppliedByEnabled => InterfaceTypes.IsPower(Connection.Type) || Connection.SuppliedBy != null;
    public override bool CurrentDrawEnabled => Connection.Type == InterfaceTypes.Supply || Connection.CurrentDraw_mA != null;
}

public class ChannelEditRow(ChannelDefinition c) : PortRow(c)
{
    public ChannelDefinition Channel { get; } = c;
    public string Label { get => Channel.Label; set => Channel.Label = (value ?? "").Trim(); }
    public bool Shared { get => Channel.Shared; set => Channel.Shared = value; }
}

/// <summary>An entry in a dropdown: the id that is stored, and the text that is shown.</summary>
public record Choice(string Id, string Text);

/// <summary>One line in the editor's definition list.</summary>
public class DefinitionItem(IDefinition def)
{
    public IDefinition Definition { get; } = def;
    public string Category => string.IsNullOrWhiteSpace(Definition.Category) ? "(no category)" : Definition.Category!;
    public string Text => (Definition is DeviceDefinition ? Definition.DisplayName : $"{Definition.PartNumber}  {Definition.Description}")
                          + (string.IsNullOrWhiteSpace(Definition.PartNumber) ? "(no part number)" : "");
    /// <summary>Shown in front of unverified items.</summary>
    public string Marker => Definition.Verified == null ? "○" : "✓";
    public string MarkerTip => Definition.Verified == null ? "Not verified against the datasheet" : $"Verified by {Definition.Verified.By} on {Definition.Verified.Date}";
}
