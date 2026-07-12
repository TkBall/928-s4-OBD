using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
