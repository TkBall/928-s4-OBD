using FluentAssertions;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Protocol;

public class BusScannerTests : IDisposable
{
    private readonly FakeKwp71Ecu _ecu = new();
    private readonly Kwp71Session _session;
    private readonly BusScanner _scanner;

    public BusScannerTests()
    {
        _session = new Kwp71Session(_ecu);
        _scanner = new BusScanner(_session);
    }

    public void Dispose() => _session.Disconnect();

    [Fact]
    public async Task Scan_ReportsRespondersWithIdentificationAndSilenceForTheRest()
    {
        _ecu.RespondToAddresses = [0x11, 0x45];

        var results = await _scanner.ScanAsync([0x11, 0x22, 0x45]);

        results.Should().HaveCount(3);
        results[0].Should().Match<BusScanResult>(r =>
            r.Address == 0x11 && r.Responded && r.Identification!.Contains("928.617.123.00"));
        results[1].Should().Match<BusScanResult>(r => r.Address == 0x22 && !r.Responded);
        results[2].Should().Match<BusScanResult>(r =>
            r.Address == 0x45 && r.Responded && r.KeyWord1 == _ecu.KeyWord1);
    }

    [Fact]
    public async Task Scan_EndsWithNoLingeringSession()
    {
        _ecu.RespondToAddresses = [0x11];

        await _scanner.ScanAsync([0x11]);

        _session.IsConnected.Should().BeFalse(
            "a scan is reconnaissance — it must not leave an ECU session running");
    }

    [Fact]
    public async Task Scan_ReportsProgressPerAddress()
    {
        _ecu.RespondToAddresses = [0x45];
        var seen = new List<BusScanResult>();
        var progress = new ImmediateProgress<BusScanResult>(seen.Add);

        await _scanner.ScanAsync([0x11, 0x45], progress);

        seen.Select(r => r.Address).Should().Equal(0x11, 0x45);
    }

    [Fact]
    public async Task Scan_Cancelled_StopsAndThrows()
    {
        _ecu.RespondToAddresses = [];
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await _scanner.Invoking(s => s.ScanAsync([0x11, 0x12], ct: cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
