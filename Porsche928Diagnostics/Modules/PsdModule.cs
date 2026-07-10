using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// PSD (Porsche Slip Differential) ECU — electronic limited-slip control,
/// physically housed with the ABS unit. Standard from MY1990.
/// UNVERIFIED ASSUMPTIONS: K-Line address and actuator channel numbers.
/// </summary>
public sealed class PsdModule : BaseEcuModule
{
    public override byte EcuAddress => 0x28;
    public override string EcuName => "PSD Slip Differential";

    private const int DefaultBleedDurationSeconds = 60;

    // Assumed actuator channels.
    private const byte ActuatorBleedPumpAndValve = 0x01;
    private const byte ActuatorTransverseLock = 0x02;
    private const byte ActuatorCancel = 0x00;

    public PsdModule(IDiagnosticSession session) : base(session) { }

    /// <summary>
    /// Hydraulic bleed: activates the PSD pump and solenoid valve for the
    /// given duration. The stop command is sent in a finally block so the
    /// pump is commanded off even when the procedure is cancelled; if
    /// communication is lost entirely, the ECU stops the actuator itself
    /// when the session's block exchange dies.
    /// </summary>
    public async Task StartBleedProcedureAsync(
        int durationSeconds = DefaultBleedDurationSeconds,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (durationSeconds < 0) durationSeconds = DefaultBleedDurationSeconds;

        progress?.Report("Activating PSD hydraulic pump and solenoid valve...");

        await ActuateAsync(ActuatorBleedPumpAndValve, ct);

        progress?.Report($"Bleed sequence active. Crack bleeder screw. Running for {durationSeconds}s.");

        try
        {
            for (int elapsed = 0; elapsed < durationSeconds; elapsed++)
            {
                await Task.Delay(1000, ct);
                int remaining = durationSeconds - elapsed - 1;
                progress?.Report($"Bleed active — {remaining}s remaining. Keep bleeder cracked until fluid flows clear.");
            }
        }
        finally
        {
            progress?.Report("Stopping bleed actuator — tighten bleeder screw now.");
            await ActuateAsync(ActuatorCancel, CancellationToken.None);
            progress?.Report("PSD bleed procedure complete.");
        }
    }

    public async Task CheckTransverseLockAsync(CancellationToken ct = default)
    {
        await ActuateAsync(ActuatorTransverseLock, ct);
        await Task.Delay(3000, ct);
        await ActuateAsync(ActuatorCancel, ct);
    }
}
