using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

/// <summary>
/// The K-Line carries exactly one ECU session. Every module operation must
/// refuse to run unless the active session belongs to that module's own
/// address — otherwise the request bytes go to a different ECU, where the
/// same channel numbers mean something else entirely (e.g. the Alarm horn
/// channel 0x01 is the PSD hydraulic pump channel 0x01).
/// </summary>
public class SessionAddressGuardTests : ModuleTestBase
{
    [Fact]
    public async Task ActivateDriveLink_WhilePsdSessionActive_ThrowsAndSendsNothing()
    {
        // The real-world hazard: PSD session active, user clicks Test Horn.
        Session.EcuAddress.Returns((byte)0x28); // PSD holds the session
        var alarm = new AlarmModule(Session);

        await alarm.Invoking(a => a.ActivateDriveLinkAsync(AlarmDriveLink.Horn))
            .Should().ThrowAsync<InvalidOperationException>();

        await Session.DidNotReceive().RequestAsync(
            Arg.Any<byte>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReadDtcs_WrongActiveSession_ThrowsAndSendsNothing()
    {
        Session.EcuAddress.Returns((byte)0x12); // EZK holds the session
        var lh = new LhModule(Session);

        await lh.Invoking(m => m.ReadDtcsAsync())
            .Should().ThrowAsync<InvalidOperationException>();

        await Session.DidNotReceive().RequestAsync(
            Arg.Any<byte>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ClearDtcs_WrongActiveSession_ThrowsAndSendsNothing()
    {
        Session.EcuAddress.Returns((byte)0x11); // LH holds the session
        var airbag = new AirbagModule(Session);

        await airbag.Invoking(m => m.ClearDtcsAsync())
            .Should().ThrowAsync<InvalidOperationException>();

        await Session.DidNotReceive().RequestAsync(
            Arg.Any<byte>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RamRead_WrongActiveSession_ThrowsAndSendsNothing()
    {
        Session.EcuAddress.Returns((byte)0x45); // Alarm holds the session
        var ezk = new EzkModule(Session);

        await ezk.Invoking(m => m.ReadSensorDataAsync())
            .Should().ThrowAsync<InvalidOperationException>();

        await Session.DidNotReceive().RequestAsync(
            Arg.Any<byte>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RamWrite_WrongActiveSession_ThrowsAndSendsNothing()
    {
        Session.EcuAddress.Returns((byte)0x11); // LH holds the session
        var alarm = new AlarmModule(Session);

        await alarm.Invoking(a => a.SetCountryCodingAsync("DE"))
            .Should().ThrowAsync<InvalidOperationException>();

        await Session.DidNotReceive().RequestAsync(
            Arg.Any<byte>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoConnectedSession_ThrowsAndSendsNothing()
    {
        Session.IsConnected.Returns(false);
        Session.EcuAddress.Returns((byte)0x28); // address matches, but session is dead
        var psd = new PsdModule(Session);

        await psd.Invoking(m => m.ReadDtcsAsync())
            .Should().ThrowAsync<InvalidOperationException>();

        await Session.DidNotReceive().RequestAsync(
            Arg.Any<byte>(), Arg.Any<byte[]>(), Arg.Any<CancellationToken>());
    }
}
