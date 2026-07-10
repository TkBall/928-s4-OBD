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
    public override byte EcuAddress => 0x11;
    public override string EcuName => "LH Jetronic 2.3";

    // Assumed ADC channels (Bosch convention: 0x01 = battery voltage,
    // 0x03 = coolant/engine temperature — matches other Bosch ECUs of the era).
    private const byte AdcBatteryVoltage = 0x01;
    private const byte AdcMafVoltage = 0x02;
    private const byte AdcEngineTemp = 0x03;
    private const byte AdcLambdaVoltage = 0x04;

    // Assumed RAM addresses.
    private const ushort RamInputSwitches = 0x0040;
    private const ushort RamEzkLinkStatus = 0x0041;
    private const ushort RamSapStatus = 0x0050;

    public LhModule(IDiagnosticSession session) : base(session) { }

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

        double mafVoltage = mafRaw * (5.0 / 255.0);
        double lambdaMv = lambdaRaw * 5.0;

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
        await ActuateAsync((byte)link, ct);
    }

    /// <summary>
    /// Stops a running drive link test. Channel 0x00 is assumed to be the
    /// "cancel actuator test" channel.
    /// </summary>
    public async Task StopDriveLinkAsync(LhDriveLink link, CancellationToken ct = default)
    {
        await ActuateAsync(0x00, ct);
    }

    /// <summary>
    /// Runs the idle / System Adaptation Program. Engine must be at operating
    /// temperature and idling. Started as an actuator-test channel; progress
    /// is polled from an assumed status byte in RAM (0x02 = complete).
    /// </summary>
    public async Task RunSystemAdaptationAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Report("Starting adaptation. Engine must be at operating temperature, idling.");

        await ActuateAsync(0x0A, ct); // assumed adaptation channel

        progress?.Report("Adaptation running — monitoring lambda closed-loop. Do not blip throttle.");

        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            await Task.Delay(5000, ct);

            var statusData = await ReadRamAsync(1, RamSapStatus, ct);
            byte status = statusData[^1];
            if (status == 0x02)
            {
                progress?.Report("Adaptation complete. Values written to ECU non-volatile RAM.");
                return;
            }
            progress?.Report($"Adaptation in progress (status=0x{status:X2})...");
        }

        progress?.Report("Adaptation timed out. Check idle quality and retry.");
    }

    /// <summary>
    /// NTC thermistor lookup table for LH engine temperature sensor.
    /// Maps raw ADC byte (0–255 representing ~0–5V) to degrees Celsius.
    /// Values derived from Bosch NTC M12 sensor characteristic curve.
    /// </summary>
    private static double NtcLookup(byte rawByte)
    {
        return rawByte switch
        {
            >= 0xE0 => -40.0,
            >= 0xC0 => -20.0,
            >= 0xA0 => 0.0,
            >= 0x80 => 20.0,
            >= 0x6A => 80.0,
            >= 0x50 => 100.0,
            >= 0x3A => 120.0,
            _ => 140.0
        };
    }
}

public enum LhDriveLink : byte
{
    TankVentValve  = 0x01,
    ResonanceFlap  = 0x02,
    FuelInjectors  = 0x03,
    IdleStabilizerValve = 0x04
}
