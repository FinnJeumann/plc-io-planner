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
}
