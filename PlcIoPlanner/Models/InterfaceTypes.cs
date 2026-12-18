namespace PlcIoPlanner.Models;

/// <summary>
/// Known interface/signal types. Types are stored as plain strings in YAML so new ones
/// can be added without breaking old files; this list is what the app offers and validates against.
/// Direction is always from the PLC's point of view.
/// </summary>
public static class InterfaceTypes
{
    // Discrete. Standard = PNP / sourcing (the common case). NPN is its own type, so a mismatch is a type mismatch.
    public const string DigitalInput = "DigitalInput";
    public const string DigitalInputNPN = "DigitalInputNPN";
    public const string DigitalOutput = "DigitalOutput";
    public const string DigitalOutputNPN = "DigitalOutputNPN";

    public const string AnalogInput = "AnalogInput";
    public const string AnalogOutput = "AnalogOutput";

    public const string SafeInput = "SafeInput";
    public const string SafeOutput = "SafeOutput";

    public const string SSI = "SSI";
    public const string IncrementalEncoder = "IncrementalEncoder";
    public const string OCT = "OCT";
    public const string Resolver = "Resolver";

    public const string MotorPower = "MotorPower";

    public const string EtherCAT = "EtherCAT";
    public const string IOLink = "IOLink";
    public const string CANopen = "CANopen";

    public const string Supply = "Supply";
    public const string Common = "Common";

    public static readonly string[] All =
    [
        DigitalInput, DigitalInputNPN, DigitalOutput, DigitalOutputNPN,
        AnalogInput, AnalogOutput, SafeInput, SafeOutput,
        SSI, IncrementalEncoder, OCT, Resolver, MotorPower,
        EtherCAT, IOLink, CANopen, Supply, Common,
    ];

    /// <summary>Supply and Common connections are "power" connections: they can go to a terminal point or a supply bus.</summary>
    public static bool IsPower(string type) => type is Supply or Common;
}

/// <summary>Known attribute keys (see REQUIREMENTS.md §8).</summary>
public static class AttributeKeys
{
    public const string Voltage = "voltage";
    public const string SignalRange = "signalRange";
    public const string MotorType = "motorType";
    public const string Feedback = "feedback";

    /// <summary>The four attributes the editor shows as their own columns.</summary>
    public static readonly string[] Known = [Voltage, SignalRange, MotorType, Feedback];

    /// <summary>Which known attributes make sense for an interface type (the editor enables only these columns).</summary>
    public static bool AppliesTo(string key, string type) => key switch
    {
        Voltage => type is InterfaceTypes.DigitalInput or InterfaceTypes.DigitalInputNPN or InterfaceTypes.DigitalOutput
                       or InterfaceTypes.DigitalOutputNPN or InterfaceTypes.SafeInput or InterfaceTypes.SafeOutput
                       or InterfaceTypes.Supply or InterfaceTypes.Common or InterfaceTypes.IOLink or InterfaceTypes.MotorPower,
        SignalRange => type is InterfaceTypes.AnalogInput or InterfaceTypes.AnalogOutput,
        MotorType => type is InterfaceTypes.MotorPower,
        Feedback => type is InterfaceTypes.MotorPower or InterfaceTypes.OCT or InterfaceTypes.SSI
                        or InterfaceTypes.Resolver or InterfaceTypes.IncrementalEncoder,
        _ => true,
    };

    /// <summary>Common values offered in the editor's dropdowns. Anything else can still be typed.</summary>
    public static string[] Suggestions(string key) => key switch
    {
        Voltage => ["24V", "5V", "12V", "48V", "230V", "400V"],
        SignalRange => ["0-10V", "±10V", "4-20mA", "0-20mA", "0.5-4.5V", "0-5V"],
        MotorType => ["Servo", "Stepper", "Induction", "Spindle", "DC"],
        Feedback => ["OCT", "SSI", "Resolver", "Incremental", "EnDat", "BiSS", "Hiperface"],
        _ => [],
    };

    /// <summary>Tidies a voltage so equal values compare equal: "24 VDC" and "24vdc" become "24V".</summary>
    public static string TidyVoltage(string v)
    {
        var s = v.Trim().Replace(" ", "");
        if (s.EndsWith("vdc", StringComparison.OrdinalIgnoreCase)) s = s[..^3] + "V";
        else if (s.EndsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[..^1] + "V";
        else if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) s += "V";
        return s;
    }
}
