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
        Porsche928Diagnostics.Models.KnownDtcDescriptions.SetLearned(null);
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

    // ---- Channel explorer ---------------------------------------------------

    private async Task StartExploreSessionAsync(byte address = 0x11)
    {
        _vm.ExploreAddressText = $"0x{address:X2}";
        await _session.InitializeAsync(address);
    }

    [Fact]
    public async Task AdcSweep_ReadsValuesAndMarksUnsupportedChannels()
    {
        // Channels 0-1 answer; everything else NACKs (typical real ECU).
        _ecu.RequestHandler = (title, data) =>
            title == Kwp71Title.ReadAdcChannel && data[0] < 2
                ? [[Kwp71Title.AdcValue, data[0], (byte)(0xA0 + data[0])]]
                : title == Kwp71Title.ReadAdcChannel
                    ? [[Kwp71Title.NotAcknowledged]]
                    : [];
        await StartExploreSessionAsync();

        await _vm.SweepAdcOnceAsync(CancellationToken.None);

        _vm.AdcCells.Should().HaveCount(32);
        _vm.AdcCells[0].ValueText.Should().Contain("A0");
        _vm.AdcCells[1].ValueText.Should().Contain("A1");
        _vm.AdcCells[2].Supported.Should().BeFalse("a NACK means the channel does not exist");
        _vm.AdcCells[0].Supported.Should().BeTrue();
    }

    [Fact]
    public async Task AdcSweep_FlagsValuesThatChangedBetweenSweeps()
    {
        byte reading = 0x10;
        _ecu.RequestHandler = (title, data) =>
            title == Kwp71Title.ReadAdcChannel && data[0] == 0
                ? [[Kwp71Title.AdcValue, 0x00, reading]]
                : [[Kwp71Title.NotAcknowledged]];
        await StartExploreSessionAsync();

        await _vm.SweepAdcOnceAsync(CancellationToken.None);
        reading = 0x99; // the operator blipped the throttle
        await _vm.SweepAdcOnceAsync(CancellationToken.None);

        _vm.AdcCells[0].Changed.Should().BeTrue("this is how the operator spots the right channel");
    }

    [Fact]
    public async Task RamPoll_ShowsWindowBytes()
    {
        _ecu.RequestHandler = (title, data) =>
            title == Kwp71Title.ReadRam
                ? [[Kwp71Title.RamContent, 0x11, 0x22, 0x33]]
                : [];
        await StartExploreSessionAsync();
        _vm.RamStartText = "0x0040";

        await _vm.PollRamOnceAsync(CancellationToken.None);

        _vm.RamCells.Should().HaveCount(3);
        _vm.RamCells[0].Label.Should().Be("0x0040");
        _vm.RamCells[2].ValueText.Should().Contain("33");
    }

    // ---- Guided fault provocation --------------------------------------------

    [Fact]
    public async Task FaultCapture_ReportsOnlyCodesNewSinceTheBaseline()
    {
        bool provoked = false;
        _ecu.RequestHandler = (title, _) =>
            title == Kwp71Title.ReadFaultMemory
                ? provoked
                    ? [[Kwp71Title.FaultCodes,
                        0x22, 0x11, 0xA0, 0x00, 0x01,   // pre-existing code
                        0x11, 0x11, 0xA0, 0x00, 0x01]]  // the provoked one
                    : [[Kwp71Title.FaultCodes, 0x22, 0x11, 0xA0, 0x00, 0x01]]
                : [];
        _vm.SelectedFaultModule = "LH";

        await _vm.CaptureFaultBaselineCommand.ExecuteAsync(null);
        provoked = true; // the operator unplugged the sensor
        await _vm.CaptureNewFaultsCommand.ExecuteAsync(null);

        _vm.NewFaults.Should().ContainSingle()
            .Which.Code.Should().Be("1111", "only the provoked code is new");
    }

    [Fact]
    public async Task SaveFaultDescription_WritesMapAndAppliesImmediately()
    {
        _ecu.RequestHandler = (title, _) =>
            title == Kwp71Title.ReadFaultMemory
                ? [[Kwp71Title.FaultCodes, 0x77, 0x01, 0xA0, 0x00, 0x01]]
                : [];
        _vm.SelectedFaultModule = "LH";
        await _vm.CaptureFaultBaselineCommand.ExecuteAsync(null); // baseline read
        _ecu.RequestHandler = (title, _) =>
            title == Kwp71Title.ReadFaultMemory
                ? [[Kwp71Title.FaultCodes,
                    0x77, 0x01, 0xA0, 0x00, 0x01,
                    0x66, 0x02, 0xA0, 0x00, 0x01]]
                : [];
        await _vm.CaptureNewFaultsCommand.ExecuteAsync(null);
        _vm.SelectedNewFault = _vm.NewFaults.Single();
        _vm.FaultDescriptionText = "Idle switch unplugged — confirmed on car";

        _vm.SaveFaultDescriptionCommand.Execute(null);

        new Porsche928Diagnostics.Models.DiagnosticTroubleCode("LH", 0x66, 0x02).Description
            .Should().Be("Idle switch unplugged — confirmed on car",
                "the description must apply to codes displayed from now on");
        File.ReadAllText(_mapPath).Should().Contain("6602");
    }

    [Fact]
    public async Task AssignAdcChannel_WritesVerifiedValueModulesSeeImmediately()
    {
        _ecu.RequestHandler = (title, data) =>
            title == Kwp71Title.ReadAdcChannel
                ? [[Kwp71Title.AdcValue, data[0], 0x50]]
                : [];
        await StartExploreSessionAsync();
        await _vm.SweepAdcOnceAsync(CancellationToken.None);
        _vm.SelectedAdcCell = _vm.AdcCells[0x07];
        _vm.SelectedAssignModule = "LH";
        _vm.AssignKeyText = "adc.mafVoltage";

        _vm.AssignAdcChannelCommand.Execute(null);

        _map.GetByte("LH", "adc.mafVoltage", 0x02).Should().Be(0x07);
        File.ReadAllText(_mapPath).Should().Contain("adc.mafVoltage");
    }
}
