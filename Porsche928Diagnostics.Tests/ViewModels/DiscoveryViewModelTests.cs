using FluentAssertions;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;
using Porsche928Diagnostics.Tests.Protocol;
using Porsche928Diagnostics.ViewModels;

namespace Porsche928Diagnostics.Tests.ViewModels;

public class DiscoveryViewModelTests : IDisposable
{
    private readonly FakeKwp71Ecu _ecu = new();
    private readonly Kwp71Session _session;
    private readonly ProtocolMap _map = new();
    private readonly string _mapPath = Path.Combine(
        Path.GetTempPath(), $"discovery-test-{Guid.NewGuid():N}.json");
    private readonly LhModule _lh;
    private readonly DiscoveryViewModel _vm;

    public DiscoveryViewModelTests()
    {
        _session = new Kwp71Session(_ecu);
        _lh = new LhModule(_session, _map);
        _vm = new DiscoveryViewModel(
            _session, new BusScanner(_session), _map, _mapPath, [_lh]);
    }

    public void Dispose()
    {
        _session.Disconnect();
        if (File.Exists(_mapPath)) File.Delete(_mapPath);
    }

    [Fact]
    public async Task ScanKnown_PopulatesResultsWithRespondersMarked()
    {
        _ecu.RespondToAddresses = [0x11, 0x45];

        await _vm.ScanKnownCommand.ExecuteAsync(null);

        _vm.ScanResults.Should().HaveCount(BusScanner.DefaultCandidates.Count);
        _vm.ScanResults.Count(r => r.Responded).Should().Be(2);
        _vm.ScanResults.Single(r => r.Address == 0x11).Identification
            .Should().Contain("928.617.123.00");
    }

    [Fact]
    public async Task AssignAddress_WritesVerifiedAddress_AndModulesSeeItImmediately()
    {
        // The whole point of the map: an assignment corrects the running app.
        _ecu.RespondToAddresses = [0x7A];
        await _vm.ScanKnownCommand.ExecuteAsync(null); // 0x7A not in candidates
        await _vm.ScanCustomCommand.ExecuteAsync("7A");
        _vm.SelectedScanResult = _vm.ScanResults.Single(r => r.Address == 0x7A);
        _vm.SelectedAssignModule = "LH";

        _vm.AssignAddressCommand.Execute(null);

        _lh.EcuAddress.Should().Be(0x7A, "the live module must pick up the verified address");
        File.Exists(_mapPath).Should().BeTrue("assignments persist immediately");
        File.ReadAllText(_mapPath).Should().Contain("verified");
    }

    [Fact]
    public void AssignAddress_NonResponder_RefusedWithError()
    {
        _vm.SelectedScanResult = new BusScanResult(0x22, false, null, null, null, null);
        _vm.SelectedAssignModule = "LH";

        _vm.AssignAddressCommand.Execute(null);

        _vm.HasError.Should().BeTrue();
        _lh.EcuAddress.Should().Be(0x11, "a silent address must never be assigned");
    }
}
