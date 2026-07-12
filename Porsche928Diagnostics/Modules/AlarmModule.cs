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
    public override byte EcuAddress => Map.GetAddress(MapKey, 0x45);
    public override string EcuName => "Alarm System";
    public override string MapKey => "ALARM";

    // Assumed RAM layout: switches(1) countryCode(2 ASCII)
    private ushort RamAlarmData => Map.GetUShort(MapKey, "ram.alarmData", 0x0040);
    private ushort RamCountryCode => Map.GetUShort(MapKey, "ram.countryCode", 0x0041);

    public AlarmModule(IDiagnosticSession session, ProtocolMap? map = null) : base(session, map) { }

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
        await ActuateAsync(DriveLinkChannel(link), ct);
    }

    private byte DriveLinkChannel(AlarmDriveLink link) => link switch
    {
        AlarmDriveLink.Horn => Map.GetByte(MapKey, "actuator.horn", 0x01),
        AlarmDriveLink.Indicators => Map.GetByte(MapKey, "actuator.indicators", 0x02),
        AlarmDriveLink.InteriorLights => Map.GetByte(MapKey, "actuator.interiorLights", 0x03),
        AlarmDriveLink.CentralLock => Map.GetByte(MapKey, "actuator.centralLock", 0x04),
        _ => (byte)link,
    };

    /// <summary>
    /// Stops the running drive link test. The cancel channel (0x00, assumed)
    /// ends whichever actuator test is active — there is no per-channel stop.
    /// </summary>
    public async Task StopDriveLinksAsync(CancellationToken ct = default)
    {
        await ActuateAsync(ActuatorCancelChannel, ct);
    }

    /// <summary>Sounds the horn briefly (2 s default), stop guaranteed.</summary>
    public Task TestHornAsync(TimeSpan? duration = null, CancellationToken ct = default)
        => ActuateTimedAsync(DriveLinkChannel(AlarmDriveLink.Horn), duration ?? TimeSpan.FromSeconds(2), ct);

    /// <summary>Flashes the indicators briefly (3 s default), stop guaranteed.</summary>
    public Task FlashIndicatorsAsync(TimeSpan? duration = null, CancellationToken ct = default)
        => ActuateTimedAsync(DriveLinkChannel(AlarmDriveLink.Indicators), duration ?? TimeSpan.FromSeconds(3), ct);
}

public enum AlarmDriveLink : byte
{
    Horn           = 0x01,
    Indicators     = 0x02,
    InteriorLights = 0x03,
    CentralLock    = 0x04
}
