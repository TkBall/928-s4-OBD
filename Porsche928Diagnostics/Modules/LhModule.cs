using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// LH Jetronic 2.3 fuel injection ECU.
/// Supports: ECU ID, fault codes, drive links (tank vent/resonance flap/injectors/ISV),
/// input signals (throttle/WOT/airco), actual values (battery voltage, temp, MAF, lambda),
/// and the idle/System Adaptation Program (SAP).
///
/// UNVERIFIED ASSUMPTIONS (validate on the car with the trace log):
/// the K-Line address, the ADC channel numbers, the RAM addresses and the
/// actuator channel numbers below. The 928's diagnostic data layout has never
/// been publicly documented.
/// </summary>
public sealed class LhModule : BaseEcuModule
{
    public override byte EcuAddress => Map.GetAddress(MapKey, 0x11);
    public override string EcuName => "LH Jetronic 2.3";
    public override string MapKey => "LH";

    // Assumed ADC channels (Bosch convention: 0x01 = battery voltage,
    // 0x03 = coolant/engine temperature — matches other Bosch ECUs of the era).
    private byte AdcBatteryVoltage => Map.GetByte(MapKey, "adc.batteryVoltage", 0x01);
    private byte AdcMafVoltage => Map.GetByte(MapKey, "adc.mafVoltage", 0x02);
    private byte AdcEngineTemp => Map.GetByte(MapKey, "adc.engineTemp", 0x03);
    private byte AdcLambdaVoltage => Map.GetByte(MapKey, "adc.lambdaVoltage", 0x04);

    // Assumed RAM addresses.
    private ushort RamInputSwitches => Map.GetUShort(MapKey, "ram.inputSwitches", 0x0040);
    private ushort RamEzkLinkStatus => Map.GetUShort(MapKey, "ram.ezkLinkStatus", 0x0041);
    private ushort RamSapStatus => Map.GetUShort(MapKey, "ram.sapStatus", 0x0050);

    public LhModule(IDiagnosticSession session, ProtocolMap? map = null) : base(session, map) { }

    /// <summary>Reads the discrete input switch states as a single bit field.</summary>
    public async Task<LhInputSignals> ReadInputSignalsAsync(CancellationToken ct = default)
    {
        var data = await ReadRamAsync(1, RamInputSwitches, ct);
        return new LhInputSignals(data[^1]);
    }

    /// <summary>
    /// Reads static (ignition-on) values: battery voltage, engine temperature,
    /// EZK synchronisation signal. Battery voltage: raw byte × 0.065 V (assumed
    /// scale, matches Bosch practice of ~15 V full range over one byte).
    /// </summary>
    public async Task<LhActualValues> ReadActualValuesAsync(CancellationToken ct = default)
    {
        byte batteryRaw = await ReadAdcAsync(AdcBatteryVoltage, ct);
        byte tempRaw = await ReadAdcAsync(AdcEngineTemp, ct);
        var ezkData = await ReadRamAsync(1, RamEzkLinkStatus, ct);

        double battery = batteryRaw * 0.065;
        double tempC = NtcLookup(tempRaw);
        bool ezkOn = ezkData[^1] != 0x00;

        return new LhActualValues(battery, 5.0, ezkOn, tempC,
            MafVoltage: 0, LambdaVoltage: 0, VehicleSpeedKph: 0,
            Coding4Cylinder: false, IsActiveReading: false);
    }

    /// <summary>Reads active (engine-running) values: MAF voltage and lambda voltage.</summary>
    public async Task<LhActualValues> ReadActiveValuesAsync(CancellationToken ct = default)
    {
        byte mafRaw = await ReadAdcAsync(AdcMafVoltage, ct);
        byte lambdaRaw = await ReadAdcAsync(AdcLambdaVoltage, ct);

        // Both channels assume the same 8-bit ADC with 5 V full scale
        // (LSB = 5/255 V); the lambda signal itself only reaches ~1 V.
        double mafVoltage = mafRaw * (5.0 / 255.0);
        double lambdaMv = lambdaRaw * (5000.0 / 255.0);

        return new LhActualValues(0, 0, false, 0,
            mafVoltage, lambdaMv, VehicleSpeedKph: 0,
            Coding4Cylinder: false, IsActiveReading: true);
    }

    /// <summary>
    /// Starts a drive link (actuator) test. In KWP-71 the actuator runs while
    /// the session's block exchange continues.
    /// </summary>
    public async Task ActivateDriveLinkAsync(LhDriveLink link, CancellationToken ct = default)
    {
        await ActuateAsync(DriveLinkChannel(link), ct);
    }

    private byte DriveLinkChannel(LhDriveLink link) => link switch
    {
        LhDriveLink.TankVentValve => Map.GetByte(MapKey, "actuator.tankVentValve", 0x01),
        LhDriveLink.ResonanceFlap => Map.GetByte(MapKey, "actuator.resonanceFlap", 0x02),
        LhDriveLink.FuelInjectors => Map.GetByte(MapKey, "actuator.fuelInjectors", 0x03),
        LhDriveLink.IdleStabilizerValve => Map.GetByte(MapKey, "actuator.idleStabilizerValve", 0x04),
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

    // Assumed actuator channel that starts the adaptation program.
    private byte ActuatorSystemAdaptation => Map.GetByte(MapKey, "actuator.systemAdaptation", 0x0A);

    /// <summary>
    /// Runs the idle / System Adaptation Program. Engine must be at operating
    /// temperature and idling. Started as an actuator-test channel; progress
    /// is polled from an assumed status byte in RAM (0x02 = complete).
    /// Unless the ECU reported completion, the adaptation is commanded to
    /// stop on the way out — cancelling only the polling would leave the
    /// program running inside the ECU.
    /// </summary>
    public async Task RunSystemAdaptationAsync(
        IProgress<string>? progress = null,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(90);
        var poll = pollInterval ?? TimeSpan.FromSeconds(5);

        bool completed = false;
        try
        {
            progress?.Report("Starting adaptation. Engine must be at operating temperature, idling.");
            await ActuateAsync(ActuatorSystemAdaptation, ct);

            progress?.Report("Adaptation running — monitoring lambda closed-loop. Do not blip throttle.");

            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (elapsed.Elapsed < limit)
            {
                await Task.Delay(poll, ct);

                var statusData = await ReadRamAsync(1, RamSapStatus, ct);
                byte status = statusData[^1];
                if (status == 0x02)
                {
                    completed = true;
                    progress?.Report("Adaptation complete. Values written to ECU non-volatile RAM.");
                    return;
                }
                progress?.Report($"Adaptation in progress (status=0x{status:X2})...");
            }

            progress?.Report("Adaptation timed out. Check idle quality and retry.");
        }
        finally
        {
            if (!completed)
            {
                var stopFailure = await TrySendActuatorCancelAsync();
                progress?.Report(stopFailure is null
                    ? "Adaptation stopped — ECU commanded to abort."
                    : "WARNING: could not command the adaptation to stop; it ends when the ECU session ends.");
            }
        }
    }

    /// <summary>
    /// NTC thermistor curve for the LH engine temperature sensor: raw ADC
    /// byte (high = cold) to °C, linearly interpolated between breakpoints.
    /// UNVERIFIED: placeholder curve shaped like a Bosch NTC M12 — validate
    /// against the car at known coolant temperatures.
    /// </summary>
    private static readonly (byte Raw, double DegC)[] NtcCurve =
    [
        (0x00, 140.0),
        (0x3A, 120.0),
        (0x50, 100.0),
        (0x6A, 80.0),
        (0x80, 20.0),
        (0xA0, 0.0),
        (0xC0, -20.0),
        (0xE0, -40.0),
    ];

    private static double NtcLookup(byte rawByte)
    {
        if (rawByte >= NtcCurve[^1].Raw)
            return NtcCurve[^1].DegC;

        for (int i = 1; i < NtcCurve.Length; i++)
        {
            if (rawByte > NtcCurve[i].Raw)
                continue;
            var (r0, t0) = NtcCurve[i - 1];
            var (r1, t1) = NtcCurve[i];
            double fraction = (rawByte - r0) / (double)(r1 - r0);
            return t0 + fraction * (t1 - t0);
        }
        return NtcCurve[^1].DegC; // unreachable: the clamp above covers >= 0xE0
    }
}

public enum LhDriveLink : byte
{
    TankVentValve  = 0x01,
    ResonanceFlap  = 0x02,
    FuelInjectors  = 0x03,
    IdleStabilizerValve = 0x04
}
