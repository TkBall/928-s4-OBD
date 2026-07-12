using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// RDK tyre pressure monitor ECU (option M482 in 1989; standard 1990–1992).
/// UNVERIFIED ASSUMPTIONS: K-Line address, RAM address and data layout.
/// </summary>
public sealed class RdkModule : BaseEcuModule
{
    public override byte EcuAddress => Map.GetAddress(MapKey, 0x30);
    public override string EcuName => "RDK Tire Pressure Monitor";
    public override string MapKey => "RDK";

    // Assumed RAM layout: switches(1) hfReceiver(1) absSpeeds(4)
    private ushort RamSensorData => Map.GetUShort(MapKey, "ram.sensorData", 0x0040);

    public RdkModule(IDiagnosticSession session, ProtocolMap? map = null) : base(session, map) { }

    public async Task<RdkSensorData> ReadSensorDataAsync(CancellationToken ct = default)
    {
        var d = await ReadRamAsync(6, RamSensorData, ct);
        if (d.Length < 1)
            throw new InvalidOperationException("RDK: Empty sensor response");

        byte switchByte = d[0];
        bool[] pressureStates =
        [
            (switchByte & 0x01) != 0,  // FL
            (switchByte & 0x02) != 0,  // FR
            (switchByte & 0x04) != 0,  // RL
            (switchByte & 0x08) != 0   // RR
        ];

        bool hfActive = d.Length > 1 && d[1] != 0x00;

        double[] absSpeed = new double[4];
        for (int i = 0; i < 4 && (i + 2) < d.Length; i++)
            absSpeed[i] = d[i + 2] * 1.5;

        return new RdkSensorData(pressureStates, hfActive, absSpeed);
    }
}
