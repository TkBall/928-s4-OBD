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

    [Fact]
    public async Task ReadActiveValuesAsync_ScalesMafAndLambda()
    {
        OnRequest(Kwp71Title.ReadAdcChannel, Kwp71Title.AdcValue, [0x80]); // 128 → 2.51 V / 640 mV

        var values = await _lh.ReadActiveValuesAsync();

        values.MafVoltage.Should().BeApproximately(128 * 5.0 / 255.0, 0.01);
        values.LambdaVoltage.Should().BeApproximately(128 * 5.0, 0.01);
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
}
