using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

public class LhModuleTests : ModuleTestBase
{
    private readonly LhModule _lh;

    public LhModuleTests()
    {
        _lh = new LhModule(Session);
        Session.EcuAddress.Returns(_lh.EcuAddress);
    }

    [Fact]
    public void EcuAddress_IsCorrect()
    {
        _lh.EcuAddress.Should().Be(0x11);
    }

    [Fact]
    public async Task ReadInputSignalsAsync_ParsesBitsCorrectly()
    {
        // RAM read returns switch byte 0x05: bits 0 (idle) and 2 (A/C) set
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x05]);

        var signals = await _lh.ReadInputSignalsAsync();

        signals.ThrottleIdleSwitch.Should().BeTrue();      // bit 0
        signals.WideOpenThrottleSwitch.Should().BeFalse(); // bit 1
        signals.AircoCompressorDemand.Should().BeTrue();   // bit 2
        signals.IdleDropGearEngagement.Should().BeFalse(); // bit 3
    }

    [Fact]
    public async Task ReadActualValuesAsync_ScalesBatteryVoltage()
    {
        // ADC reads: battery raw 0xD4 = 212 → 212 × 0.065 = 13.78 V
        OnRequest(Kwp71Title.ReadAdcChannel, Kwp71Title.AdcValue, [0xD4]);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x01]); // EZK link active

        var values = await _lh.ReadActualValuesAsync();

        values.BatteryVoltage.Should().BeApproximately(13.78, 0.01);
        values.EzkOnSignal.Should().BeTrue();
    }

    // The NTC curve must interpolate between breakpoints — the engine's
    // 20–80 °C warm-up range was previously a single 60 °C jump.
    [Theory]
    [InlineData(0x6A, 80.0)]   // exact breakpoint
    [InlineData(0x5D, 90.0)]   // halfway between 80 °C and 100 °C — normal operating range
    [InlineData(0x75, 50.0)]   // halfway between 20 °C and 80 °C — warm-up
    [InlineData(0xF0, -40.0)]  // clamped at the cold end
    public async Task ReadActualValuesAsync_InterpolatesNtcCurve(byte raw, double expected)
    {
        OnRequest(Kwp71Title.ReadAdcChannel, Kwp71Title.AdcValue, [raw]);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x00]);

        var values = await _lh.ReadActualValuesAsync();

        values.EngineTemperatureDegC.Should().BeApproximately(expected, 0.5);
    }

    [Fact]
    public async Task ReadActiveValuesAsync_ScalesMafAndLambda()
    {
        // Both channels share the assumed 8-bit / 5 V ADC, so both must use
        // the same 5/255 LSB: MAF in volts, lambda in millivolts.
        OnRequest(Kwp71Title.ReadAdcChannel, Kwp71Title.AdcValue, [0x80]);

        var values = await _lh.ReadActiveValuesAsync();

        values.MafVoltage.Should().BeApproximately(128 * 5.0 / 255.0, 0.01);
        values.LambdaVoltage.Should().BeApproximately(128 * 5000.0 / 255.0, 0.1);
        values.IsActiveReading.Should().BeTrue();
    }

    [Fact]
    public async Task ActivateDriveLinkAsync_SendsActuatorTestWithChannel()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);

        await _lh.ActivateDriveLinkAsync(LhDriveLink.TankVentValve);

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d.Length == 1 && d[0] == (byte)LhDriveLink.TankVentValve),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadDtcsAsync_ParsesFiveByteFaultEntries()
    {
        // Two KWP-71 fault entries of 5 bytes each; second slot empty (0xFF)
        OnRequest(Kwp71Title.ReadFaultMemory, Kwp71Title.FaultCodes,
            [0x21, 0x04, 0xA0, 0x00, 0x01,
             0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);

        var dtcs = await _lh.ReadDtcsAsync();

        dtcs.Should().ContainSingle();
        dtcs[0].Module.Should().Be("LH");
        dtcs[0].RawByte1.Should().Be(0x21);
        dtcs[0].RawByte2.Should().Be(0x04);
    }

    [Fact]
    public async Task ClearDtcsAsync_SendsClearFaultMemory()
    {
        OnRequestAckOnly(Kwp71Title.ClearFaultMemory);

        await _lh.ClearDtcsAsync();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ClearFaultMemory, Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadEcuIdentificationAsync_ReturnsSessionIdentification()
    {
        Session.EcuAddress.Returns((byte)0x11);
        Session.EcuIdentification.Returns(["928.617.123.00"]);

        var id = await _lh.ReadEcuIdentificationAsync();

        id.ToString().Should().Contain("928.617.123.00");
    }

    [Fact]
    public async Task ReadEcuIdentificationAsync_WrongActiveSession_Throws()
    {
        Session.EcuAddress.Returns((byte)0x12); // EZK session active, not LH

        await _lh.Invoking(m => m.ReadEcuIdentificationAsync())
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task RunSystemAdaptationAsync_Cancelled_CommandsEcuStop()
    {
        // "Stop" must abort the adaptation inside the ECU, not just the polling.
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x01]); // still running
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await _lh.Invoking(m => m.RunSystemAdaptationAsync(
                timeout: TimeSpan.FromSeconds(30),
                pollInterval: TimeSpan.FromMilliseconds(10),
                ct: cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunSystemAdaptationAsync_TimedOut_CommandsEcuStop()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x01]); // never completes

        await _lh.RunSystemAdaptationAsync(
            timeout: TimeSpan.FromMilliseconds(50),
            pollInterval: TimeSpan.FromMilliseconds(10));

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunSystemAdaptationAsync_Completed_DoesNotSendStop()
    {
        // A completed adaptation has written NVRAM; do not disturb it.
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x02]); // complete

        await _lh.RunSystemAdaptationAsync(
            timeout: TimeSpan.FromSeconds(30),
            pollInterval: TimeSpan.FromMilliseconds(10));

        await Session.DidNotReceive().RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }
}
