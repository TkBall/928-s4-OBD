using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// PSD (Porsche Slip Differential) ECU — electronic limited-slip control,
/// physically housed with the ABS unit. Standard from MY1990.
/// UNVERIFIED ASSUMPTIONS: K-Line address and actuator channel numbers.
/// </summary>
public sealed class PsdModule : BaseEcuModule
{
    public override byte EcuAddress => Map.GetAddress(MapKey, 0x28);
    public override string EcuName => "PSD Slip Differential";
    public override string MapKey => "PSD";

    private const int DefaultBleedDurationSeconds = 60;

    // Assumed actuator channels.
    private byte ActuatorBleedPumpAndValve => Map.GetByte(MapKey, "actuator.bleedPumpAndValve", 0x01);
    private byte ActuatorTransverseLock => Map.GetByte(MapKey, "actuator.transverseLock", 0x02);

    public PsdModule(IDiagnosticSession session, ProtocolMap? map = null) : base(session, map) { }

    /// <summary>
    /// One bleed progress report. SecondsRemaining is set on countdown ticks
    /// and null for informational messages.
    /// </summary>
    public sealed record BleedProgress(int? SecondsRemaining, string Message);

    /// <summary>
    /// Hydraulic bleed: activates the PSD pump and solenoid valve for the
    /// given duration. The activation sits inside the try so the stop command
    /// is attempted on every exit path — including a partially-delivered
    /// activation (garbled ack) — and the stop itself never masks the
    /// exception that ended the procedure. If the stop command fails, the
    /// operator is warned via progress and, when nothing else went wrong, an
    /// exception: the pump only stops once the ECU session dies.
    /// </summary>
    public async Task StartBleedProcedureAsync(
        int durationSeconds = DefaultBleedDurationSeconds,
        IProgress<BleedProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (durationSeconds < 0) durationSeconds = DefaultBleedDurationSeconds;

        const string pumpWarning =
            "WARNING: the stop command failed — the pump may still be running. " +
            "It stops when the ECU session ends; switch the ignition off if in doubt.";

        void Report(string message, int? secondsRemaining = null)
            => progress?.Report(new BleedProgress(secondsRemaining, message));

        Exception? stopFailure;
        try
        {
            Report("Activating PSD hydraulic pump and solenoid valve...");
            await ActuateAsync(ActuatorBleedPumpAndValve, ct);

            Report($"Bleed sequence active. Crack bleeder screw. Running for {durationSeconds}s.",
                durationSeconds);
            for (int elapsed = 0; elapsed < durationSeconds; elapsed++)
            {
                await Task.Delay(1000, ct);
                int remaining = durationSeconds - elapsed - 1;
                Report($"Bleed active — {remaining}s remaining. Keep bleeder cracked until fluid flows clear.",
                    remaining);
            }
        }
        finally
        {
            Report("Stopping bleed actuator — tighten bleeder screw now.");
            stopFailure = await TrySendActuatorCancelAsync();
            Report(stopFailure is null ? "PSD bleed procedure complete." : pumpWarning);
        }

        // Only reached when the bleed itself succeeded: escalate a failed stop.
        if (stopFailure is not null)
            throw new InvalidOperationException($"PSD bleed: {pumpWarning}", stopFailure);
    }

    /// <summary>Engages the transverse lock for 3 s, stop guaranteed.</summary>
    public Task CheckTransverseLockAsync(CancellationToken ct = default)
        => ActuateTimedAsync(ActuatorTransverseLock, TimeSpan.FromSeconds(3), ct);
}
