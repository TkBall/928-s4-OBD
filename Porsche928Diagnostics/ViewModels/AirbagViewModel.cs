using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.ViewModels;

public partial class AirbagViewModel : ViewModelBase
{
    private readonly AirbagModule _module;
    private readonly IDiagnosticSession _session;

    public ObservableCollection<DiagnosticTroubleCode> Dtcs { get; } = [];

    [ObservableProperty] private bool _isSessionActive;
    [ObservableProperty] private string _ecuId = "Not read";
    [ObservableProperty] private string _downtimeClock = "Not read";
    [ObservableProperty] private bool _crashEventRecorded;
    [ObservableProperty] private bool _driverBagFired;
    [ObservableProperty] private bool _passengerBagFired;
    [ObservableProperty] private bool _seatbeltFired;

    public AirbagViewModel(AirbagModule module, IDiagnosticSession session)
    {
        _module = module;
        _session = session;
        _session.SessionStateChanged += (_, _) => OnUi(() =>
            IsSessionActive = _session.IsConnected && _session.EcuAddress == _module.EcuAddress);
    }

    [RelayCommand]
    private async Task ConnectEcuAsync() => await RunBusyAsync(async () =>
    {
        await _session.InitializeAsync(_module.EcuAddress);
        var id = await _module.ReadEcuIdentificationAsync();
        EcuId = id.ToString();
        IsSessionActive = true;
        SetStatus($"Airbag ECU connected: {id}");
    }, _session, "Initializing Airbag session...");

    [RelayCommand]
    private async Task ReadDtcsAsync() => await RunBusyAsync(async () =>
    {
        var dtcs = await _module.ReadDtcsAsync();
        Dtcs.Clear();
        foreach (var dtc in dtcs) Dtcs.Add(dtc);
        SetStatus(dtcs.Count == 0 ? "No airbag fault codes." : $"{dtcs.Count} fault code(s).");
    }, _session);

    [RelayCommand]
    private async Task ClearDtcsAsync()
    {
        if (!Confirm("Clear all fault codes from Airbag ECU non-volatile RAM?\nThis cannot be undone.", "Clear Fault Codes")) return;
        await RunBusyAsync(async () =>
        {
            await _module.ClearDtcsAsync();
            Dtcs.Clear();
            SetStatus("Airbag fault codes cleared.");
        }, _session);
    }

    [RelayCommand]
    private void CopyDtcs()
    {
        if (Dtcs.Count == 0) { SetStatus("No fault codes to copy."); return; }
        CopyToClipboard(string.Join(Environment.NewLine, Dtcs.Select(d => d.ToString())));
        SetStatus($"{Dtcs.Count} fault code(s) copied to clipboard.");
    }

    [RelayCommand]
    private async Task ReadAirbagDataAsync() => await RunBusyAsync(async () =>
    {
        var data = await _module.ReadAirbagDataAsync();
        DowntimeClock = $"{data.DowntimeClock.TotalHours:F1} hours ({(int)data.DowntimeClock.TotalSeconds}s)";
        CrashEventRecorded = data.CrashEventRecorded;
        DriverBagFired = data.DriverBagFired;
        PassengerBagFired = data.PassengerBagFired;
        SeatbeltFired = data.SeatbeltPretensionerFired;

        if (data.CrashEventRecorded)
            SetStatus("WARNING: Crash deployment data recorded in non-volatile memory.", isError: true);
        else
            SetStatus($"Downtime: {DowntimeClock}. No crash events.");
    }, _session, "Reading airbag data...");
}
