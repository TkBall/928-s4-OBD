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
}
