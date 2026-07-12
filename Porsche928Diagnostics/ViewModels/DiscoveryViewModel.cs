using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.ViewModels;

/// <summary>
/// On-car protocol discovery. Findings are written to the protocol map as
/// "verified" and take effect immediately — modules read every 928-specific
/// number through the map, so no rebuild or restart is needed.
/// </summary>
public partial class DiscoveryViewModel : ViewModelBase
{
    private readonly IDiagnosticSession _session;
    private readonly BusScanner _scanner;
    private readonly ProtocolMap _map;
    private readonly string _mapPath;
    private readonly IReadOnlyList<BaseEcuModule> _modules;
    private CancellationTokenSource? _scanCts;

    public ObservableCollection<BusScanResult> ScanResults { get; } = [];
    public IReadOnlyList<string> ModuleKeys { get; }

    [ObservableProperty] private BusScanResult? _selectedScanResult;
    [ObservableProperty] private string? _selectedAssignModule;
    [ObservableProperty] private bool _scanRunning;
    [ObservableProperty] private string _customAddressText = "";

    public string ProtocolMapPath => _mapPath;

    public DiscoveryViewModel(
        IDiagnosticSession session,
        BusScanner scanner,
        ProtocolMap map,
        string mapPath,
        IReadOnlyList<BaseEcuModule> modules)
    {
        _session = session;
        _scanner = scanner;
        _map = map;
        _mapPath = mapPath;
        _modules = modules;
        ModuleKeys = modules.Select(m => m.MapKey).ToList();
        ProbeModuleKeys = modules.Where(m => m is not AirbagModule).Select(m => m.MapKey).ToList();
    }

    // ---- Bus scan ------------------------------------------------------------

    [RelayCommand]
    private Task ScanKnownAsync()
        => RunScanAsync(BusScanner.DefaultCandidates, "known candidate addresses", clear: true);

    [RelayCommand]
    private Task ScanFullRangeAsync()
    {
        if (!Confirm(
            "Probe every address 0x01–0x7F?\n\nEach silent address costs a few seconds " +
            "of 5-baud clocking — the full sweep takes several minutes. Ignition must stay ON.",
            "Full Bus Scan"))
            return Task.CompletedTask;
        return RunScanAsync(BusScanner.FullRange.ToList(), "the full address range", clear: true);
    }

    /// <summary>Probes one specific address (hex, e.g. "7A" or "0x7A").</summary>
    [RelayCommand]
    private Task ScanCustomAsync(string? addressText)
    {
        var text = (addressText ?? CustomAddressText).Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (!byte.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out byte address) || address == 0)
        {
            SetStatus($"'{text}' is not a valid ECU address (hex 01–7F).", isError: true);
            return Task.CompletedTask;
        }
        return RunScanAsync([address], $"address 0x{address:X2}", clear: false);
    }

    private async Task RunScanAsync(IReadOnlyList<byte> addresses, string label, bool clear)
    {
        if (!_session.IsPortOpen)
        {
            SetStatus("Not connected — use Connect in the toolbar first.", isError: true);
            return;
        }

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        ScanRunning = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                if (clear) ScanResults.Clear();
                var progress = new SyncProgress<BusScanResult>(r => OnUi(() =>
                {
                    ScanResults.Add(r);
                    SetStatus(r.Responded
                        ? $"0x{r.Address:X2} RESPONDED: {r.Identification}"
                        : $"0x{r.Address:X2} silent...");
                }));

                var results = await _scanner.ScanAsync(addresses, progress, _scanCts.Token);

                int found = results.Count(r => r.Responded);
                SetStatus($"Scan of {label} complete — {found} of {results.Count} addresses responded. " +
                          "Select a responder and assign it to a module.");
            }, $"Scanning {label}... (each address costs a few seconds of 5-baud clocking)");
        }
        finally
        {
            ScanRunning = false;
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    private void AssignAddress()
    {
        if (SelectedScanResult is not { Responded: true } result)
        {
            SetStatus("Select a scan result that actually responded.", isError: true);
            return;
        }
        if (SelectedAssignModule is not string moduleKey)
        {
            SetStatus("Select which module the responder is.", isError: true);
            return;
        }

        _map.SetAddress(moduleKey, result.Address, verified: true,
            notes: $"bus scan; ECU identified as: {result.Identification}");
        SaveMap();
        SetStatus($"{moduleKey} address verified as {result.AddressHex} — in effect immediately, saved to {Path.GetFileName(_mapPath)}.");
    }

    // ---- Channel explorer -----------------------------------------------------
    //
    // Meaning comes from correlation with physical reality: the grid polls
    // continuously while the operator changes something on the car (blips the
    // throttle, opens a door) and watches which cell lights up as changed.

    private const int AdcChannelCount = 32;   // 0x00–0x1F
    private const byte RamWindowLength = 16;

    public ObservableCollection<ChannelCellViewModel> AdcCells { get; } = [];
    public ObservableCollection<ChannelCellViewModel> RamCells { get; } = [];

    [ObservableProperty] private string _exploreAddressText = "0x11";
    [ObservableProperty] private string _ramStartText = "0x0040";
    [ObservableProperty] private bool _explorerRunning;
    [ObservableProperty] private ChannelCellViewModel? _selectedAdcCell;
    [ObservableProperty] private string? _assignKeyText;

    private CancellationTokenSource? _explorerCts;

    [RelayCommand]
    private Task StartAdcSweepAsync() => RunExplorerLoopAsync(SweepAdcOnceAsync, "ADC sweep");

    [RelayCommand]
    private Task StartRamPollAsync() => RunExplorerLoopAsync(PollRamOnceAsync, "RAM poll");

    [RelayCommand]
    private void StopExplorer() => _explorerCts?.Cancel();

    private async Task RunExplorerLoopAsync(Func<CancellationToken, Task<bool>> pollOnce, string label)
    {
        if (!_session.IsPortOpen)
        {
            SetStatus("Not connected — use Connect in the toolbar first.", isError: true);
            return;
        }
        if (ParseByteText(ExploreAddressText) is not byte address)
        {
            SetStatus($"'{ExploreAddressText}' is not a valid ECU address (hex).", isError: true);
            return;
        }

        _explorerCts?.Cancel();
        _explorerCts?.Dispose();
        _explorerCts = new CancellationTokenSource();
        var ct = _explorerCts.Token;
        ExplorerRunning = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                if (!_session.IsConnected || _session.EcuAddress != address)
                    await _session.InitializeAsync(address, ct);

                SetStatus($"{label} running on 0x{address:X2} — change something physical and watch for highlighted cells.");
                while (!ct.IsCancellationRequested)
                {
                    if (!await pollOnce(ct))
                    {
                        SetStatus("Session lost — reconnect and start again.", isError: true);
                        return;
                    }
                    await Task.Delay(250, ct);
                }
            }, $"Starting {label}...");
        }
        catch (OperationCanceledException)
        {
            SetStatus($"{label} stopped.");
        }
        finally
        {
            ExplorerRunning = false;
        }
    }

    /// <summary>One pass over all ADC channels; false when the session died.</summary>
    public async Task<bool> SweepAdcOnceAsync(CancellationToken ct)
    {
        EnsureCells(AdcCells, AdcChannelCount, i => $"0x{i:X2}");
        for (int ch = 0; ch < AdcChannelCount; ch++)
        {
            ct.ThrowIfCancellationRequested();
            var cell = AdcCells[ch];
            if (!cell.Supported)
                continue; // a NACKed channel stays dead — no point re-asking every sweep
            try
            {
                var blocks = await _session.RequestAsync(Kwp71Title.ReadAdcChannel, [(byte)ch], ct);
                var data = blocks.FirstOrDefault(b => b.Data.Length > 0)?.Data;
                if (data is { Length: > 0 })
                    OnUi(() => cell.Update(data[^1]));
            }
            catch (Kwp71NackException)
            {
                OnUi(cell.MarkUnsupported);
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
            {
                return false; // transport failure — session is gone
            }
        }
        return true;
    }

    /// <summary>One read of the RAM window; false when the session died.</summary>
    public async Task<bool> PollRamOnceAsync(CancellationToken ct)
    {
        if (ParseUShortText(RamStartText) is not ushort start)
        {
            SetStatus($"'{RamStartText}' is not a valid RAM address (hex).", isError: true);
            return true;
        }
        try
        {
            var blocks = await _session.RequestAsync(
                Kwp71Title.ReadRam, [RamWindowLength, (byte)(start >> 8), (byte)(start & 0xFF)], ct);
            var data = blocks.FirstOrDefault(b => b.Data.Length > 0)?.Data;
            if (data is null) return true;

            OnUi(() =>
            {
                EnsureCells(RamCells, data.Length, i => $"0x{start + i:X4}");
                for (int i = 0; i < data.Length; i++)
                    RamCells[i].Update(data[i]);
            });
            return true;
        }
        catch (Kwp71NackException)
        {
            SetStatus("ECU rejected the RAM read (NACK) — try another address.", isError: true);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            return false;
        }
    }

    [RelayCommand]
    private void AssignAdcChannel()
    {
        if (SelectedAdcCell is not { Supported: true } cell)
        {
            SetStatus("Select a supported ADC channel cell first.", isError: true);
            return;
        }
        AssignValue(SelectedAssignModule, AssignKeyText, cell.Index, "ADC channel via channel explorer");
    }

    [RelayCommand]
    private void AssignRamAddress()
    {
        if (ParseUShortText(RamStartText) is not ushort start)
        {
            SetStatus($"'{RamStartText}' is not a valid RAM address (hex).", isError: true);
            return;
        }
        AssignValue(SelectedAssignModule, AssignKeyText, start, "RAM window start via channel explorer");
    }

    private void AssignValue(string? moduleKey, string? key, int value, string note)
    {
        if (moduleKey is null)
        {
            SetStatus("Select which module to write the value for.", isError: true);
            return;
        }
        if (string.IsNullOrWhiteSpace(key))
        {
            SetStatus("Enter the map key to assign (e.g. adc.mafVoltage).", isError: true);
            return;
        }

        _map.SetValue(moduleKey, key.Trim(), value, verified: true, notes: note);
        SaveMap();
        SetStatus($"{moduleKey}.{key.Trim()} = 0x{value:X2} (verified) — in effect immediately.");
    }

    // ---- Guided fault provocation ---------------------------------------------
    //
    // The only ground truth for fault-code meanings is causing a known fault:
    // read a baseline, have the operator unplug the sensor, read again — the
    // difference is the code for exactly that fault.

    public ObservableCollection<DiagnosticTroubleCode> NewFaults { get; } = [];

    [ObservableProperty] private string? _selectedFaultModule;
    [ObservableProperty] private DiagnosticTroubleCode? _selectedNewFault;
    [ObservableProperty] private string? _faultDescriptionText;
    [ObservableProperty] private int _faultBaselineCount = -1;

    private HashSet<(byte, byte)>? _faultBaseline;

    [RelayCommand]
    private async Task CaptureFaultBaselineAsync()
    {
        var module = FindModule(SelectedFaultModule);
        if (module is null)
        {
            SetStatus("Select which module to capture faults from.", isError: true);
            return;
        }
        await RunBusyAsync(async () =>
        {
            await EnsureSessionAsync(module.EcuAddress);
            var dtcs = await module.ReadDtcsAsync();
            _faultBaseline = dtcs.Select(d => (d.RawByte1, d.RawByte2)).ToHashSet();
            FaultBaselineCount = _faultBaseline.Count;
            NewFaults.Clear();
            SetStatus($"Baseline captured: {FaultBaselineCount} stored code(s). " +
                      "Now provoke the fault (e.g. unplug the sensor, ignition ON), then click Capture New Faults.");
        }, _session, "Reading fault memory baseline...");
    }

    [RelayCommand]
    private async Task CaptureNewFaultsAsync()
    {
        var module = FindModule(SelectedFaultModule);
        if (module is null || _faultBaseline is null)
        {
            SetStatus("Capture a baseline first.", isError: true);
            return;
        }
        await RunBusyAsync(async () =>
        {
            await EnsureSessionAsync(module.EcuAddress);
            var dtcs = await module.ReadDtcsAsync();
            NewFaults.Clear();
            foreach (var dtc in dtcs.Where(d => !_faultBaseline.Contains((d.RawByte1, d.RawByte2))))
                NewFaults.Add(dtc);
            SetStatus(NewFaults.Count == 0
                ? "No new codes since the baseline — the ECU may need a drive cycle or ignition cycle to log the fault."
                : $"{NewFaults.Count} new code(s) — select one, describe what you provoked, and save.");
        }, _session, "Re-reading fault memory...");
    }

    [RelayCommand]
    private void SaveFaultDescription()
    {
        if (SelectedNewFault is not { } fault)
        {
            SetStatus("Select a newly captured fault code first.", isError: true);
            return;
        }
        if (string.IsNullOrWhiteSpace(FaultDescriptionText))
        {
            SetStatus("Describe what you provoked (e.g. 'MAF unplugged').", isError: true);
            return;
        }

        _map.SetFaultCode(fault.RawByte1, fault.RawByte2, FaultDescriptionText.Trim(),
            verified: true, notes: $"provoked on module {SelectedFaultModule}");
        KnownDtcDescriptions.SetOverlay(_map.GetFaultCodeDescriptions());
        SaveMap();
        SetStatus($"DTC {fault.Code} = \"{FaultDescriptionText.Trim()}\" saved (verified) — displayed from now on.");
    }

    // ---- Actuator probe ---------------------------------------------------------
    //
    // Manual only, one channel at a time, brief pulse with guaranteed stop.
    // Never automated, and never on the airbag ECU (enforced in AirbagModule).

    public IReadOnlyList<string> ProbeModuleKeys { get; private set; } = [];

    [ObservableProperty] private string? _selectedProbeModule;
    [ObservableProperty] private string _probeChannelText = "0x05";
    [ObservableProperty] private int _probeDurationMs = 1000;
    [ObservableProperty] private string? _probeKeyText = "actuator.";

    [RelayCommand]
    private async Task ProbeActuatorAsync()
    {
        var module = FindModule(SelectedProbeModule);
        if (module is null)
        {
            SetStatus("Select which module to probe.", isError: true);
            return;
        }
        if (ParseByteText(ProbeChannelText) is not byte channel || channel == 0)
        {
            SetStatus($"'{ProbeChannelText}' is not a valid actuator channel (hex 01–FF).", isError: true);
            return;
        }
        int durationMs = Math.Clamp(ProbeDurationMs, 250, 5000);

        if (!Confirm(
            $"Pulse actuator channel 0x{channel:X2} on the {module.EcuName} for {durationMs} ms?\n\n" +
            "You do not know what this channel drives. Engine OFF unless the procedure requires " +
            "otherwise, and be ready to observe what clicks, moves or sounds.",
            "Actuator Probe"))
            return;

        await RunBusyAsync(async () =>
        {
            await EnsureSessionAsync(module.EcuAddress);
            await module.ProbeActuatorAsync(channel, TimeSpan.FromMilliseconds(durationMs));
            SetStatus($"Channel 0x{channel:X2} pulsed and stopped. Note what physically happened, " +
                      "then assign the channel to its actuator.* key.");
        }, _session, $"Pulsing actuator channel 0x{channel:X2}...");
    }

    [RelayCommand]
    private void AssignProbeChannel()
    {
        if (ParseByteText(ProbeChannelText) is not byte channel)
        {
            SetStatus($"'{ProbeChannelText}' is not a valid actuator channel (hex).", isError: true);
            return;
        }
        AssignValue(SelectedProbeModule, ProbeKeyText, channel, "identified by actuator probe");
    }

    // ---- Shared helpers ----------------------------------------------------------

    private BaseEcuModule? FindModule(string? mapKey)
        => _modules.FirstOrDefault(m => m.MapKey == mapKey);

    private async Task EnsureSessionAsync(byte address)
    {
        if (!_session.IsConnected || _session.EcuAddress != address)
            await _session.InitializeAsync(address);
    }

    private static void EnsureCells(
        ObservableCollection<ChannelCellViewModel> cells, int count, Func<int, string> label)
    {
        if (cells.Count == count) return;
        cells.Clear();
        for (int i = 0; i < count; i++)
            cells.Add(new ChannelCellViewModel(i, label(i)));
    }

    private static byte? ParseByteText(string text)
        => ParseUShortText(text) is ushort v and <= 0xFF ? (byte)v : null;

    private static ushort? ParseUShortText(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        return ushort.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out ushort v) ? v : null;
    }

    private void SaveMap()
    {
        if (!_map.Save(_mapPath))
            SetStatus($"Could not write {_mapPath} — the change applies to this run only.", isError: true);
    }

    /// <summary>
    /// Synchronous progress: marshalled via OnUi by the receiver, without
    /// Progress&lt;T&gt;'s thread-pool posting (which is non-deterministic in
    /// tests and needless here).
    /// </summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
