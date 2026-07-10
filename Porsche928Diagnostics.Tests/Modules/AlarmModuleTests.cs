using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

public class AlarmModuleTests : ModuleTestBase
{
    private readonly AlarmModule _alarm;

    public AlarmModuleTests()
    {
        _alarm = new AlarmModule(Session);
    }

    [Fact]
    public void EcuAddress_IsCorrect()
    {
        _alarm.EcuAddress.Should().Be(0x45);
    }

    [Fact]
    public async Task ReadAlarmDataAsync_ParsesSwitchesAndCountryCode()
    {
        // Switch byte 0x0A: luggage lid (bit 1) and motion sensor (bit 3); country "DE"
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0x0A, (byte)'D', (byte)'E']);

        var data = await _alarm.ReadAlarmDataAsync();

        data.EngineLidSwitchOpen.Should().BeFalse();
        data.LuggageLidSwitchOpen.Should().BeTrue();
        data.GloveCompartmentSwitchOpen.Should().BeFalse();
        data.InteriorMotionSensorActive.Should().BeTrue();
        data.CountryCode.Should().Be("DE");
    }

    [Fact]
    public async Task SetCountryCodingAsync_WritesTwoAsciiBytes()
    {
        OnRequestAckOnly(Kwp71Title.WriteRam);

        await _alarm.SetCountryCodingAsync("GB");

        await Session.Received(1).RequestAsync(
            Kwp71Title.WriteRam,
            Arg.Is<byte[]>(d => d.Length == 5 && d[0] == 2 && d[3] == (byte)'G' && d[4] == (byte)'B'),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetCountryCodingAsync_RejectsWrongLength()
    {
        await _alarm.Invoking(a => a.SetCountryCodingAsync("GBR"))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ActivateDriveLinkAsync_SendsActuatorChannel()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);

        await _alarm.ActivateDriveLinkAsync(AlarmDriveLink.Horn);

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == (byte)AlarmDriveLink.Horn),
            Arg.Any<CancellationToken>());
    }
}
