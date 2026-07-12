using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// Airbag ECU (US MY1990, all markets from 1991).
/// UNVERIFIED ASSUMPTIONS: K-Line address, RAM address and data layout.
/// </summary>
public sealed class AirbagModule : BaseEcuModule
{
    public override byte EcuAddress => Map.GetAddress(MapKey, 0x40);
    public override string EcuName => "Airbag (TRW)";
    public override string MapKey => "AIRBAG";

    // Assumed RAM layout: downtime(3, big-endian seconds) crashFlags(1).
    // Crash flag bits (assumed): 0 driver bag fired, 1 passenger bag fired,
    // 2 seatbelt pretensioner fired, 3 crash event recorded without
    // deployment (the ECU logs hard decelerations below the firing threshold).
    private ushort RamAirbagData => Map.GetUShort(MapKey, "ram.airbagData", 0x0040);

    public AirbagModule(IDiagnosticSession session, ProtocolMap? map = null) : base(session, map) { }

    /// <summary>
    /// Never. An unknown actuator channel on this ECU could command a squib
    /// circuit — probing is forbidden at the code level, not just in the UI.
    /// </summary>
    public override Task ProbeActuatorAsync(byte channel, TimeSpan duration, CancellationToken ct = default)
        => throw new NotSupportedException(
            "Actuator probing on the airbag ECU is forbidden — an unknown channel could command a squib circuit.");

    public async Task<AirbagData> ReadAirbagDataAsync(CancellationToken ct = default)
    {
        var d = await ReadRamAsync(4, RamAirbagData, ct);
        if (d.Length < 4)
            throw new InvalidOperationException("Airbag: Insufficient response data");

        int downtimeSeconds = (d[0] << 16) | (d[1] << 8) | d[2];
        byte crashByte = d[3];

        bool driverFired    = (crashByte & 0x01) != 0;
        bool passengerFired = (crashByte & 0x02) != 0;
        bool seatbeltFired  = (crashByte & 0x04) != 0;
        bool crashRecorded  = (crashByte & 0x08) != 0
                              || driverFired || passengerFired || seatbeltFired;

        return new AirbagData(
            TimeSpan.FromSeconds(downtimeSeconds),
            crashRecorded, driverFired, passengerFired, seatbeltFired,
            crashByte
        );
    }
}
