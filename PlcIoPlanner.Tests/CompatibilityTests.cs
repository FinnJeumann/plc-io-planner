using PlcIoPlanner.Models;
using PlcIoPlanner.Services;

namespace PlcIoPlanner.Tests;

public class CompatibilityTests
{
    private static ConnectionDefinition Conn(string type, params (string k, string v)[] attrs) =>
        new() { Id = "c", Name = "c", Type = type, Attributes = attrs.ToDictionary(a => a.k, a => a.v) };

    private static ChannelDefinition Ch(string type, params (string k, string v)[] attrs) =>
        new() { Id = "ch", Label = "1", Type = type, Attributes = attrs.ToDictionary(a => a.k, a => a.v) };

    [Fact]
    public void Servo_motor_cannot_go_on_stepper_channel()
    {
        var r = CompatibilityService.Check(
            Conn(InterfaceTypes.MotorPower, ("motorType", "Servo"), ("feedback", "OCT")),
            Ch(InterfaceTypes.MotorPower, ("motorType", "Stepper")));
        Assert.Equal(CompatLevel.Blocked, r.Level);
        Assert.Contains("motorType", r.Reason);
    }

    [Fact]
    public void Servo_motor_matches_servo_channel()
    {
        var r = CompatibilityService.Check(
            Conn(InterfaceTypes.MotorPower, ("motorType", "Servo"), ("feedback", "OCT")),
            Ch(InterfaceTypes.MotorPower, ("motorType", "servo"), ("feedback", "OCT")));
        Assert.Equal(CompatLevel.Ok, r.Level);
    }

    [Fact]
    public void Npn_input_cannot_go_on_standard_input()
    {
        var r = CompatibilityService.Check(Conn(InterfaceTypes.DigitalInputNPN), Ch(InterfaceTypes.DigitalInput));
        Assert.Equal(CompatLevel.Blocked, r.Level);
    }

    [Fact]
    public void Missing_attribute_on_either_side_is_unverified_not_ok()
    {
        var r1 = CompatibilityService.Check(Conn(InterfaceTypes.DigitalInput), Ch(InterfaceTypes.DigitalInput, ("voltage", "24V")));
        var r2 = CompatibilityService.Check(Conn(InterfaceTypes.DigitalInput, ("voltage", "24V")), Ch(InterfaceTypes.DigitalInput));
        Assert.Equal(CompatLevel.Unverified, r1.Level);
        Assert.Equal(CompatLevel.Unverified, r2.Level);
    }

    [Theory]
    [InlineData("24V", "24 VDC", CompatLevel.Ok)]
    [InlineData("24V", "5V", CompatLevel.Blocked)]
    public void Voltage_comparison(string dev, string ch, CompatLevel expected)
    {
        var r = CompatibilityService.Check(Conn(InterfaceTypes.Supply, ("voltage", dev)), Ch(InterfaceTypes.Supply, ("voltage", ch)));
        Assert.Equal(expected, r.Level);
    }

    [Theory]
    [InlineData("0.5-4.5V", "0-10V", CompatLevel.Ok)]
    [InlineData("0-10V", "0-10V", CompatLevel.Ok)]
    [InlineData("±5V", "±10V", CompatLevel.Ok)]
    [InlineData("-10-10V", "0-10V", CompatLevel.Blocked)]
    [InlineData("4-20mA", "0-10V", CompatLevel.Blocked)]
    [InlineData("weird", "0-10V", CompatLevel.Unverified)]
    public void Signal_range_must_fit(string dev, string ch, CompatLevel expected)
    {
        var r = CompatibilityService.Check(Conn(InterfaceTypes.AnalogInput, ("signalRange", dev)), Ch(InterfaceTypes.AnalogInput, ("signalRange", ch)));
        Assert.Equal(expected, r.Level);
    }

    [Fact]
    public void Supply_bus_checks_voltage_only()
    {
        var bus = new SupplyBus { Id = "b", Name = "5V", Voltage = "5V" };
        Assert.Equal(CompatLevel.Blocked, CompatibilityService.Check(Conn(InterfaceTypes.Supply, ("voltage", "24V")), bus).Level);
        Assert.Equal(CompatLevel.Ok, CompatibilityService.Check(Conn(InterfaceTypes.Supply, ("voltage", "5V")), bus).Level);
        Assert.Equal(CompatLevel.Blocked, CompatibilityService.Check(Conn(InterfaceTypes.DigitalInput, ("voltage", "5V")), bus).Level);
    }
}
