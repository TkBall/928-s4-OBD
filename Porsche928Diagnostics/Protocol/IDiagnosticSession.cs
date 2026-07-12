namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// A diagnostic session with one ECU on the K-Line bus. Only one ECU session
/// can be active at a time — the bus is a single shared wire and the KWP-71
/// session requires a continuous block exchange (keepalive) with its ECU.
/// Initializing a new address ends any previous session.
/// </summary>
public interface IDiagnosticSession
{
    bool IsConnected { get; }
    bool IsPortOpen { get; }
    byte EcuAddress { get; }
    byte KeyWord1 { get; }
    byte KeyWord2 { get; }

    /// <summary>
    /// ASCII identification strings the ECU pushed during initialization
    /// (KWP-71 ECUs send one or more 0xF6 blocks with part number / version).
    /// </summary>
    IReadOnlyList<string> EcuIdentification { get; }

    /// <summary>
    /// Raised whenever the session state changes: successful initialization,
    /// keepalive failure, disconnect, or end of session. May be raised from a
    /// background thread — subscribers touching UI state must marshal.
    /// Recompute from IsConnected/EcuAddress; the event carries no payload.
    /// </summary>
    event EventHandler? SessionStateChanged;

    /// <summary>
    /// Performs the 5-baud slow init and KWP-71 handshake with the ECU at
    /// the given address, then starts the keepalive exchange.
    /// </summary>
    Task InitializeAsync(byte ecuAddress, CancellationToken ct = default);

    /// <summary>
    /// Sends one request block and returns every response block the ECU sends
    /// before its acknowledge. Throws on NACK (title 0x0A) from the ECU.
    /// An empty list means the ECU acknowledged without data (normal for
    /// commands like clear fault memory).
    /// </summary>
    Task<IReadOnlyList<Kwp71Block>> RequestAsync(byte title, byte[] data, CancellationToken ct = default);

    /// <summary>Politely ends the session (end-communication block) and stops the keepalive.</summary>
    Task EndSessionAsync();

    /// <summary>Immediately marks the session as disconnected and stops the keepalive.</summary>
    void Disconnect();
}
