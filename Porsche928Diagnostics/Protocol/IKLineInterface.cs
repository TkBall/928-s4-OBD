namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// Direction of a traced K-Line event.
/// </summary>
public enum KLineTraceDirection
{
    Transmit,
    Receive,
    Info
}

/// <summary>
/// A single traced K-Line event: one byte sent or received, or an
/// informational marker (init started, buffer flushed, error).
/// </summary>
public sealed record KLineTraceEvent(KLineTraceDirection Direction, byte? Value, string? Message)
{
    public override string ToString() => Direction switch
    {
        KLineTraceDirection.Transmit => $"TX {Value:X2}",
        KLineTraceDirection.Receive => $"RX {Value:X2}",
        _ => $"-- {Message}"
    };
}

/// <summary>
/// Abstraction over the K-Line serial transport (a VAG KKL-style interface
/// presented as a COM port). The K-Line is a single bidirectional wire, so
/// every transmitted byte is also received back as an echo; WriteByte is
/// responsible for consuming and verifying that echo.
/// </summary>
public interface IKLineInterface : IDisposable
{
    bool IsOpen { get; }
    string PortName { get; }
    int BaudRate { get; }

    /// <summary>Raised for every byte sent/received and for informational markers.</summary>
    event EventHandler<KLineTraceEvent>? Trace;

    /// <summary>Opens the serial port at the given baud rate, 8N1, no flow control, RTS/DTR de-asserted.</summary>
    void Open(string portName, int baudRate);

    void Close();

    /// <summary>
    /// Writes one byte to the K-Line and consumes the bus echo.
    /// Throws InvalidOperationException if the echo is missing (interface not
    /// connected to the bus) or differs from what was sent (bus collision).
    /// </summary>
    void WriteByte(byte b);

    /// <summary>
    /// Reads one byte from the bus.
    /// Throws TimeoutException if nothing arrives within the timeout.
    /// </summary>
    byte ReadByte(int timeoutMs);

    /// <summary>
    /// For 5-baud initialization: manually transmits one byte at 5 baud
    /// by toggling the serial port BREAK signal (200 ms per bit, LSB first).
    /// Flushes the receive buffer afterwards — break toggling leaves framing
    /// garbage (0x00 bytes) in the UART receive buffer.
    /// </summary>
    void SendByte5Baud(byte b);

    /// <summary>Discards any pending received bytes.</summary>
    void FlushReceiveBuffer();
}
