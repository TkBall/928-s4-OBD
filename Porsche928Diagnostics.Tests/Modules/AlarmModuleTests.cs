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
        Session.EcuAddress.Returns(_alarm.EcuAddress);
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

    [Fact]
    public async Task TestHornAsync_ActivatesThenAlwaysStops()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);

        await _alarm.TestHornAsync(TimeSpan.FromMilliseconds(50));

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == (byte)AlarmDriveLink.Horn),
            Arg.Any<CancellationToken>());
        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TestHornAsync_StopFails_ThrowsLoudly()
    {
        // If the horn cannot be commanded off, silence is the wrong response —
        // the keepalive holds the session (and the horn) on indefinitely.
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        Session.RequestAsync(
                Kwp71Title.ActuatorTest,
                Arg.Is<byte[]>(d => d[0] == 0x00),
                Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Kwp71Block>>(_ => throw new TimeoutException("no ack"));

        await _alarm.Invoking(a => a.TestHornAsync(TimeSpan.FromMilliseconds(50)))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*may still be active*");
    }

    [Fact]
    public async Task FlashIndicatorsAsync_Cancelled_StillCommandsStop()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await _alarm.Invoking(a => a.FlashIndicatorsAsync(TimeSpan.FromSeconds(30), cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }
}
