using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

public class PsdModuleTests : ModuleTestBase
{
    private readonly PsdModule _psd;

    public PsdModuleTests()
    {
        _psd = new PsdModule(Session);
        Session.EcuAddress.Returns(_psd.EcuAddress);
    }

    [Fact]
    public void EcuAddress_IsCorrect()
    {
        _psd.EcuAddress.Should().Be(0x28);
    }

    [Fact]
    public async Task StartBleedProcedureAsync_ActivatesThenAlwaysStops()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);

        await _psd.StartBleedProcedureAsync(durationSeconds: 1);

        // Start on the pump channel (0x01), then the cancel channel (0x00)
        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x01), Arg.Any<CancellationToken>());
        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartBleedProcedureAsync_Cancelled_StillSendsStop()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await _psd.Invoking(p => p.StartBleedProcedureAsync(durationSeconds: 60, ct: cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }

    /// <summary>Makes the cancel-actuator command (channel 0x00) fail on the bus.</summary>
    private void StopCommandFails()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        Session.RequestAsync(
                Kwp71Title.ActuatorTest,
                Arg.Is<byte[]>(d => d[0] == 0x00),
                Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Kwp71Block>>(_ => throw new TimeoutException("K-Line timeout"));
    }

    [Fact]
    public async Task StartBleedProcedureAsync_StopFails_ThrowsPumpWarningNotSilentSuccess()
    {
        StopCommandFails();
        var messages = new List<string>();
        var progress = new ImmediateProgress<PsdModule.BleedProgress>(p => messages.Add(p.Message));

        await _psd.Invoking(p => p.StartBleedProcedureAsync(durationSeconds: 1, progress))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*pump may still be running*");

        messages.Should().Contain(m => m.Contains("pump may still be running"));
    }

    [Fact]
    public async Task StartBleedProcedureAsync_CancelledAndStopFails_CancellationIsNotMasked()
    {
        StopCommandFails();
        var messages = new List<string>();
        var progress = new ImmediateProgress<PsdModule.BleedProgress>(p => messages.Add(p.Message));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        // The stop failure must not replace the cancellation the caller expects...
        await _psd.Invoking(p => p.StartBleedProcedureAsync(durationSeconds: 60, progress, cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        // ...but the operator must still be warned about the pump.
        messages.Should().Contain(m => m.Contains("pump may still be running"));
    }

    [Fact]
    public async Task StartBleedProcedureAsync_ReportsTypedCountdown()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        var reports = new List<PsdModule.BleedProgress>();
        var progress = new ImmediateProgress<PsdModule.BleedProgress>(reports.Add);

        await _psd.StartBleedProcedureAsync(durationSeconds: 2, progress);

        reports.Where(r => r.SecondsRemaining is not null)
            .Select(r => r.SecondsRemaining!.Value)
            .Should().ContainInOrder(1, 0);
    }

    [Fact]
    public async Task CheckTransverseLockAsync_Cancelled_StillCommandsStop()
    {
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await _psd.Invoking(p => p.CheckTransverseLockAsync(cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartBleedProcedureAsync_ActivationFails_StillCommandsStop()
    {
        // Activation may fail after the ECU already latched the command (e.g.
        // a garbled ack), so the stop must be attempted regardless.
        OnRequestAckOnly(Kwp71Title.ActuatorTest);
        Session.RequestAsync(
                Kwp71Title.ActuatorTest,
                Arg.Is<byte[]>(d => d[0] == 0x01),
                Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Kwp71Block>>(_ => throw new TimeoutException("no ack"));

        await _psd.Invoking(p => p.StartBleedProcedureAsync(durationSeconds: 1))
            .Should().ThrowAsync<TimeoutException>();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x00), Arg.Any<CancellationToken>());
    }
}
