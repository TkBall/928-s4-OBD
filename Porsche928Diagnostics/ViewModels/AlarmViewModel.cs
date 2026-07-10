using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.ViewModels;

public partial class AlarmViewModel : ViewModelBase
{
    private readonly AlarmModule _module;
    private readonly IDiagnosticSession _session;

    public ObservableCollection<DiagnosticTroubleCode> Dtcs { get; } = [];
    public ObservableCollection<string> CountryCodeOptions { get; } = ["DE", "GB", "US", "FR", "IT", "JP"];

    [ObservableProperty] private bool _isSessionActive;
    [ObservableProperty] private string _ecuId = "Not read";
    [ObservableProperty] private string _countryCode = "Unknown";
    [ObservableProperty] private string? _selectedCountryCode;
    [ObservableProperty] private bool _engineLidOpen;
    [ObservableProperty] private bool _luggageLidOpen;
    [ObservableProperty] private bool _gloveBoxOpen;
    [ObservableProperty] private bool _motionSensorActive;

    public AlarmViewModel(AlarmModule module, IDiagnosticSession session)
    {
        _module = module;
        _session = session;
    }

    [RelayCommand]
    private async Task ConnectEcuAsync() => await RunBusyAsync(async () =>
    {
        await _session.InitializeAsync(_module.EcuAddress);
        var id = await _module.ReadEcuIdentificationAsync();
        EcuId = id.ToString();
        IsSessionActive = true;
        SetStatus($"Alarm ECU connected: {id}");
    }, _session, "Initializing Alarm session...");

    [RelayCommand]
    private async Task ReadDtcsAsync() => await RunBusyAsync(async () =>
    {
        var dtcs = await _module.ReadDtcsAsync();
        Dtcs.Clear();
        foreach (var dtc in dtcs) Dtcs.Add(dtc);
        SetStatus(dtcs.Count == 0 ? "No alarm fault codes." : $"{dtcs.Count} fault code(s).");
    }, _session);

    [RelayCommand]
    private async Task ClearDtcsAsync()
    {
        if (!Confirm("Clear all fault codes from Alarm ECU non-volatile RAM?\nThis cannot be undone.", "Clear Fault Codes")) return;
        await RunBusyAsync(async () =>
        {
            await _module.ClearDtcsAsync();
            Dtcs.Clear();
            SetStatus("Alarm fault codes cleared.");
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
    private async Task ReadAlarmDataAsync() => await RunBusyAsync(async () =>
    {
        var data = await _module.ReadAlarmDataAsync();
        CountryCode = data.CountryCode;
        EngineLidOpen = data.EngineLidSwitchOpen;
        LuggageLidOpen = data.LuggageLidSwitchOpen;
        GloveBoxOpen = data.GloveCompartmentSwitchOpen;
        MotionSensorActive = data.InteriorMotionSensorActive;
        SetStatus($"Country: {data.CountryCode}  Engine lid: {(data.EngineLidSwitchOpen ? "OPEN" : "closed")}");
    }, _session, "Reading alarm input states...");

    [RelayCommand]
    private async Task SetCountryCodingAsync()
    {
        if (SelectedCountryCode is null) return;
        if (!Confirm($"Write country coding '{SelectedCountryCode}' to Alarm ECU?\nThis overwrites the current setting.", "Write Country Code")) return;
        await RunBusyAsync(async () =>
        {
            await _module.SetCountryCodingAsync(SelectedCountryCode);
            CountryCode = SelectedCountryCode;
            SetStatus($"Country coding set to {SelectedCountryCode}.");
        }, _session, "Writing country coding...");
    }

    [RelayCommand]
    private async Task ActivateHornAsync() => await RunBusyAsync(async () =>
    {
        await _module.ActivateDriveLinkAsync(AlarmDriveLink.Horn);
        await Task.Delay(2000);
        await _module.StopDriveLinkAsync(AlarmDriveLink.Horn);
        SetStatus("Horn test complete.");
    }, _session, "Testing horn...");

    [RelayCommand]
    private async Task FlashIndicatorsAsync() => await RunBusyAsync(async () =>
    {
        await _module.ActivateDriveLinkAsync(AlarmDriveLink.Indicators);
        await Task.Delay(3000);
        await _module.StopDriveLinkAsync(AlarmDriveLink.Indicators);
        SetStatus("Indicator test complete.");
    }, _session, "Flashing indicators...");
}
