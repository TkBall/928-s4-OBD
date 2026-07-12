using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// Alarm / central locking ECU (option M533; diagnosable from MY1991).
/// UNVERIFIED ASSUMPTIONS: K-Line address, RAM addresses, data layout and
/// actuator channel numbers.
/// </summary>
public sealed class AlarmModule : BaseEcuModule
{
    public override byte EcuAddress => 0x45;
    public override string EcuName => "Alarm System";

    // Assumed RAM layout: switches(1) countryCode(2 ASCII)
    private const ushort RamAlarmData = 0x0040;
    private const ushort RamCountryCode = 0x0041;

    private const byte ActuatorCancel = 0x00;

    public AlarmModule(IDiagnosticSession session) : base(session) { }

    public async Task<AlarmData> ReadAlarmDataAsync(CancellationToken ct = default)
    {
        var d = await ReadRamAsync(3, RamAlarmData, ct);
        if (d.Length < 3)
            throw new InvalidOperationException("Alarm: Insufficient response data");

        byte switchByte = d[0];
        string countryCode = $"{(char)d[1]}{(char)d[2]}";

        return new AlarmData(
            countryCode,
            EngineLidSwitchOpen:        (switchByte & 0x01) != 0,
            LuggageLidSwitchOpen:       (switchByte & 0x02) != 0,
            GloveCompartmentSwitchOpen: (switchByte & 0x04) != 0,
            InteriorMotionSensorActive: (switchByte & 0x08) != 0,
            switchByte
        );
    }

    public async Task SetCountryCodingAsync(string countryCode, CancellationToken ct = default)
    {
        if (countryCode.Length != 2)
            throw new ArgumentException("Country code must be exactly 2 characters", nameof(countryCode));

        await WriteRamAsync(RamCountryCode, [(byte)countryCode[0], (byte)countryCode[1]], ct);
    }

    public async Task ActivateDriveLinkAsync(AlarmDriveLink link, CancellationToken ct = default)
    {
        await ActuateAsync((byte)link, ct);
    }

    public async Task StopDriveLinkAsync(AlarmDriveLink link, CancellationToken ct = default)
    {
        await ActuateAsync(ActuatorCancel, ct);
    }

    /// <summary>Sounds the horn briefly (2 s default), stop guaranteed.</summary>
    public Task TestHornAsync(TimeSpan? duration = null, CancellationToken ct = default)
        => ActuateTimedAsync((byte)AlarmDriveLink.Horn, duration ?? TimeSpan.FromSeconds(2), ct);

    /// <summary>Flashes the indicators briefly (3 s default), stop guaranteed.</summary>
    public Task FlashIndicatorsAsync(TimeSpan? duration = null, CancellationToken ct = default)
        => ActuateTimedAsync((byte)AlarmDriveLink.Indicators, duration ?? TimeSpan.FromSeconds(3), ct);
}

public enum AlarmDriveLink : byte
{
    Horn           = 0x01,
    Indicators     = 0x02,
    InteriorLights = 0x03,
    CentralLock    = 0x04
}
