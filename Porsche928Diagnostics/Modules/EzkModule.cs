using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// EZK mapped ignition ECU.
/// UNVERIFIED ASSUMPTIONS: K-Line address, RAM addresses and data layout —
/// validate against the car with the trace log.
/// </summary>
public sealed class EzkModule : BaseEcuModule
{
    public override byte EcuAddress => Map.GetAddress(MapKey, 0x12);
    public override string EcuName => "EZK Ignition Control";
    public override string MapKey => "EZK";

    // Assumed RAM layout: rpm(2) load(1) temp(1) coding(1) spare(1) throttle(1)
    private ushort RamSensorData => Map.GetUShort(MapKey, "ram.sensorData", 0x0040);
    private ushort RamKnockCounts => Map.GetUShort(MapKey, "ram.knockCounts", 0x0060);

    public EzkModule(IDiagnosticSession session, ProtocolMap? map = null) : base(session, map) { }

    public async Task<EzkSensorData> ReadSensorDataAsync(CancellationToken ct = default)
    {
        var d = await ReadRamAsync(7, RamSensorData, ct);
        if (d.Length < 7)
            throw new InvalidOperationException("EZK: Insufficient sensor data bytes");

        int rpm = (d[0] << 8) | d[1];
        double load = (d[2] / 255.0) * 100.0;
        double tempC = d[3] * 0.75 - 40.0;
        string transmission = (d[4] & 0x01) != 0 ? "Manual" : "Automatic";
        bool throttleActive = d[6] != 0x00;

        return new EzkSensorData(rpm, load, tempC, transmission, throttleActive,
            KnockCountPerCylinder: new int[8]);
    }

    /// <summary>Knock event counters, one byte per cylinder (V8: cylinders 1–8).</summary>
    public async Task<int[]> ReadKnockCountsAsync(CancellationToken ct = default)
    {
        var d = await ReadRamAsync(8, RamKnockCounts, ct);

        var counts = new int[8];
        for (int i = 0; i < Math.Min(8, d.Length); i++)
            counts[i] = d[i];

        return counts;
    }
}
