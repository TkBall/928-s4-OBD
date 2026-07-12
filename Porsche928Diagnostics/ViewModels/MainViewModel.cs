using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;
using Porsche928Diagnostics.Theme;

namespace Porsche928Diagnostics.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly KLineInterface _kLine = new();
    private readonly Kwp71Session _session;
    private StreamWriter? _traceWriter;

    public ObservableCollection<string> AvailablePorts { get; } = [];

    /// <summary>
    /// 9600 baud is the usual rate for KWP-71-era Bosch ECUs and the default.
    /// 4800 and 10400 are offered because the 928 modules' rate has never been
    /// publicly documented — if init fails with a sync error, try another rate.
    /// </summary>
    public ObservableCollection<int> AvailableBaudRates { get; } = [4800, 9600, 10400];

    [ObservableProperty]
    private int _selectedBaudRate = 9600;

    [ObservableProperty]
    private AppTheme _currentTheme = ThemeService.CurrentPreference;

    [RelayCommand]
    private void SetTheme(AppTheme theme)
    {
        ThemeService.SetPreference(theme);
        CurrentTheme = theme;
    }

    [ObservableProperty]
    private string? _selectedPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected))]
    private bool _isConnected;

    public bool IsDisconnected => !IsConnected;

    public LhViewModel Lh { get; }
    public EzkViewModel Ezk { get; }
    public PsdViewModel Psd { get; }
    public RdkViewModel Rdk { get; }
    public AirbagViewModel Airbag { get; }
    public AlarmViewModel Alarm { get; }
    public DigitalDashViewModel DigitalDash { get; }

    public MainViewModel()
    {
        _session = new Kwp71Session(_kLine);
        _kLine.Trace += OnKLineTrace;
        Lh = new LhViewModel(new LhModule(_session), _session);
        Ezk = new EzkViewModel(new EzkModule(_session), _session);
        Psd = new PsdViewModel(new PsdModule(_session), _session);
        Rdk = new RdkViewModel(new RdkModule(_session), _session);
        Airbag = new AirbagViewModel(new AirbagModule(_session), _session);
        Alarm = new AlarmViewModel(new AlarmModule(_session), _session);
        DigitalDash = new DigitalDashViewModel(new DigitalDashModule());

        RefreshPorts();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var port in SerialPort.GetPortNames().OrderBy(p => p))
            AvailablePorts.Add(port);
        if (AvailablePorts.Count > 0 && SelectedPort == null)
            SelectedPort = AvailablePorts[0];
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (SelectedPort is null) return;
        await RunBusyAsync(async () =>
        {
            OpenTraceLog();
            _kLine.Open(SelectedPort, SelectedBaudRate);
            SetStatus($"Connected to {SelectedPort} at {SelectedBaudRate:N0} baud. Bus traffic is logged to {Path.GetFileName(TraceLogPath)}.");
            IsConnected = true;
            await Task.CompletedTask;
        }, $"Opening {SelectedPort}...");
    }

    private bool CanConnect() => !IsConnected && SelectedPort != null;

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private async Task DisconnectAsync()
    {
        await RunBusyAsync(async () =>
        {
            // Politely end the ECU session (best effort) before dropping the port.
            await _session.EndSessionAsync();
            _kLine.Close();
            CloseTraceLog();
            IsConnected = false;
            SetStatus("Disconnected.");
        }, "Disconnecting...");
    }

    /// <summary>
    /// Best-effort cleanup on application exit: end the ECU session, close
    /// the port and flush the trace log. Called from App.OnExit off the UI
    /// context (EndSessionAsync must not be sync-waited on the UI thread).
    /// </summary>
    public void Shutdown()
    {
        try
        {
            if (_kLine.IsOpen)
                Task.Run(() => _session.EndSessionAsync()).Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Exit must not be blocked by a dead bus.
        }
        _session.Disconnect();
        _kLine.Close();
        CloseTraceLog();
    }

    // ---- K-Line trace log --------------------------------------------------
    //
    // Every byte on the bus is appended to a plain-text log next to the exe.
    // Because the 928's diagnostic protocol has never been publicly
    // documented, this log is the primary tool for validating (and where
    // necessary correcting) the protocol assumptions against the real car.

    public string TraceLogPath { get; private set; } = string.Empty;

    private void OpenTraceLog()
    {
        try
        {
            string dir = Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
            TraceLogPath = Path.Combine(dir, $"kline-trace-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            _traceWriter = new StreamWriter(TraceLogPath, append: false) { AutoFlush = true };
            _traceWriter.WriteLine($"# Porsche 928 K-Line trace, started {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _traceWriter = null; // e.g. exe folder read-only — trace is best-effort
        }
    }

    private readonly object _traceLock = new();

    private void OnKLineTrace(object? sender, KLineTraceEvent e)
    {
        // Trace events arrive from serial worker threads and the keepalive loop.
        lock (_traceLock)
        {
            _traceWriter?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {e}");
        }
    }

    private void CloseTraceLog()
    {
        lock (_traceLock)
        {
            _traceWriter?.Dispose();
            _traceWriter = null;
        }
    }
}
