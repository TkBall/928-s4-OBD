using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Modules;

/// <summary>
/// Provides the KWP-71 services shared by all ECU modules: identification,
/// fault memory read/clear, and helpers for RAM/ADC reads and actuator tests.
///
/// All methods assume an active session has already been established for this
/// module's address by IDiagnosticSession.InitializeAsync().
///
/// IMPORTANT: the well-known KWP-71 block titles (read/clear fault memory,
/// ACK, end) are family-standard, but the 928-specific payload layouts, RAM
/// addresses and actuator channel numbers used by the subclasses have never
/// been publicly documented — they are assumptions to be validated against
/// the car using the trace log.
/// </summary>
public abstract class BaseEcuModule : IEcuModule
{
    protected readonly IDiagnosticSession Session;

    /// <summary>
    /// The protocol map every 928-specific number is read through, so on-car
    /// discoveries override the compiled defaults without a rebuild. Modules
    /// share one map in the app; tests get a private empty one by default.
    /// </summary>
    protected readonly ProtocolMap Map;

    public abstract byte EcuAddress { get; }
    public abstract string EcuName { get; }

    /// <summary>Short stable key for this module in the protocol map ("LH", "EZK", ...).</summary>
    public abstract string MapKey { get; }

    protected BaseEcuModule(IDiagnosticSession session, ProtocolMap? map = null)
    {
        Session = session;
        Map = map ?? new ProtocolMap();
    }

    /// <summary>
    /// The K-Line carries exactly one ECU session, so every operation must
    /// verify the active session belongs to this module's address before
    /// touching the bus — the same RAM address or actuator channel number
    /// means something different (and possibly dangerous) on another ECU.
    /// </summary>
    protected void EnsureOwnSession()
    {
        if (!Session.IsConnected)
            throw new InvalidOperationException(
                $"{EcuName}: no active ECU session — initialize this module first.");
        if (Session.EcuAddress != EcuAddress)
            throw new InvalidOperationException(
                $"{EcuName}: the active session belongs to ECU 0x{Session.EcuAddress:X2}, " +
                $"not this module (0x{EcuAddress:X2}) — initialize this module first.");
    }

    /// <summary>Sends one request block after verifying the session is ours.</summary>
    protected Task<IReadOnlyList<Kwp71Block>> RequestAsync(byte title, byte[] data, CancellationToken ct)
    {
        EnsureOwnSession();
        return Session.RequestAsync(title, data, ct);
    }

    /// <summary>
    /// Returns the identification the ECU pushed during session init
    /// (KWP-71 ECUs transmit their ID blocks unprompted after the keyword
    /// handshake — there is no separate request).
    /// </summary>
    public Task<EcuIdentification> ReadEcuIdentificationAsync(CancellationToken ct = default)
    {
        EnsureOwnSession();
        return Task.FromResult(new EcuIdentification(Session.EcuIdentification.ToArray()));
    }

    public async Task<IReadOnlyList<DiagnosticTroubleCode>> ReadDtcsAsync(CancellationToken ct = default)
    {
        var blocks = await RequestAsync(Kwp71Title.ReadFaultMemory, [], ct);

        var dtcs = new List<DiagnosticTroubleCode>();
        foreach (var block in blocks)
        {
            if (block.Title != Kwp71Title.FaultCodes)
                continue;
            ParseFaultData(block.Data, dtcs);
        }
        return dtcs.AsReadOnly();
    }

    /// <summary>
    /// KWP-71 fault memory entries are 5 bytes each (code hi, code lo,
    /// status, and two frequency/condition bytes). An all-0xFF entry means
    /// "no fault stored". If the data length doesn't divide by 5, fall back
    /// to plain 2-byte pairs. Entry layout is an assumption for the 928.
    /// </summary>
    private void ParseFaultData(byte[] data, List<DiagnosticTroubleCode> dtcs)
    {
        int unit = data.Length % 5 == 0 ? 5 : 2;
        for (int i = 0; i + 1 < data.Length; i += unit)
        {
            byte b1 = data[i];
            byte b2 = data[i + 1];
            if ((b1 == 0xFF && b2 == 0xFF) || (b1 == 0x00 && b2 == 0x00))
                continue; // empty slot / end of list
            dtcs.Add(new DiagnosticTroubleCode(MapKey, b1, b2));
        }
    }

    public async Task ClearDtcsAsync(CancellationToken ct = default)
    {
        // The ECU answers with a plain ACK (no data) when the clear succeeds;
        // RequestAsync throws on NACK.
        await RequestAsync(Kwp71Title.ClearFaultMemory, [], ct);
    }

    // ---- Helpers for subclasses -------------------------------------------

    /// <summary>Reads <paramref name="count"/> bytes of ECU RAM at the given address.</summary>
    protected async Task<byte[]> ReadRamAsync(byte count, ushort address, CancellationToken ct = default)
    {
        var blocks = await RequestAsync(
            Kwp71Title.ReadRam, [count, (byte)(address >> 8), (byte)(address & 0xFF)], ct);
        var data = FirstDataBlock(blocks)
            ?? throw new InvalidOperationException($"{EcuName}: ECU returned no data for RAM read 0x{address:X4}.");
        return data;
    }

    /// <summary>Reads one ADC channel (battery voltage, temperatures, ...).</summary>
    protected async Task<byte> ReadAdcAsync(byte channel, CancellationToken ct = default)
    {
        var blocks = await RequestAsync(Kwp71Title.ReadAdcChannel, [channel], ct);
        var data = FirstDataBlock(blocks);
        if (data is null || data.Length == 0)
            throw new InvalidOperationException($"{EcuName}: ECU returned no data for ADC channel 0x{channel:X2}.");
        return data[^1]; // ADC responses may repeat the channel number first
    }

    /// <summary>Assumed "cancel the running actuator test" channel.</summary>
    protected const byte ActuatorCancelChannel = 0x00;

    /// <summary>Starts an actuator (drive link) test on the given channel.</summary>
    protected async Task ActuateAsync(byte channel, CancellationToken ct = default)
    {
        await RequestAsync(Kwp71Title.ActuatorTest, [channel], ct);
    }

    /// <summary>
    /// Commands the cancel-actuator channel and returns any failure instead of
    /// throwing — for cleanup paths, where a throw would mask the exception
    /// that got us there. Deliberately ignores cancellation: the stop command
    /// must go out even (especially) when the operation was cancelled.
    /// A null return means the ECU acknowledged the stop.
    /// </summary>
    protected async Task<Exception?> TrySendActuatorCancelAsync()
    {
        try
        {
            await ActuateAsync(ActuatorCancelChannel, CancellationToken.None);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>
    /// Runs an actuator for a fixed duration with the stop guaranteed on every
    /// exit path (cancellation, bus failure, partially-delivered activation).
    /// The keepalive holds the session — and therefore the actuator — alive
    /// indefinitely, so a failed stop is escalated rather than swallowed.
    /// </summary>
    protected async Task ActuateTimedAsync(byte channel, TimeSpan duration, CancellationToken ct = default)
    {
        Exception? stopFailure;
        try
        {
            await ActuateAsync(channel, ct);
            await Task.Delay(duration, ct);
        }
        finally
        {
            stopFailure = await TrySendActuatorCancelAsync();
        }
        if (stopFailure is not null)
            throw new InvalidOperationException(
                $"{EcuName}: the actuator stop command failed — the output may still be active. " +
                "It stops when the ECU session ends; switch the ignition off if in doubt.",
                stopFailure);
    }

    /// <summary>
    /// Discovery probe: pulses an arbitrary actuator channel briefly with the
    /// guaranteed stop, so the operator can identify channels by ear/eye.
    /// Duration is clamped to 5 s. AirbagModule forbids this entirely.
    /// </summary>
    public virtual Task ProbeActuatorAsync(byte channel, TimeSpan duration, CancellationToken ct = default)
    {
        var clamped = duration > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : duration;
        return ActuateTimedAsync(channel, clamped, ct);
    }

    /// <summary>Writes bytes to ECU RAM at the given address.</summary>
    protected async Task WriteRamAsync(ushort address, byte[] bytes, CancellationToken ct = default)
    {
        var payload = new byte[3 + bytes.Length];
        payload[0] = (byte)bytes.Length;
        payload[1] = (byte)(address >> 8);
        payload[2] = (byte)(address & 0xFF);
        bytes.CopyTo(payload, 3);
        await RequestAsync(Kwp71Title.WriteRam, payload, ct);
    }

    private static byte[]? FirstDataBlock(IReadOnlyList<Kwp71Block> blocks)
        => blocks.FirstOrDefault(b => b.Data.Length > 0)?.Data;
}
