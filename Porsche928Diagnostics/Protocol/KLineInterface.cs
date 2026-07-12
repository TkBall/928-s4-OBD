using System.Diagnostics;
using System.IO.Ports;

namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// Serial-port implementation of IKLineInterface for a VAG KKL-style
/// USB interface cable (FTDI FT232R recommended; the FTDI driver supports the
/// non-standard automotive baud rates such as 10,400).
///
/// A KKL cable is logically non-inverting: UART idle/mark (TX high) puts the
/// K-Line at battery voltage (~12 V), and asserting BREAK (TX low/space) pulls
/// the K-Line to ground. No custom level-shifting circuit is required.
///
/// Because the K-Line is a single wire shared by tester and ECU, the cable's
/// receiver hears everything the tester transmits. WriteByte therefore reads
/// back and verifies the echo of every byte it sends — this also serves as a
/// wiring check (no echo = not connected to the bus).
///
/// RTS and DTR are held de-asserted: on some KKL cables these lines drive the
/// L-Line or force the K-Line low, which would jam the bus.
/// </summary>
public sealed class KLineInterface : IKLineInterface
{
    private SerialPort? _port;

    /// <summary>Time to wait for our own transmit echo before concluding the bus is not wired.</summary>
    private const int EchoTimeoutMs = 100;

    /// <summary>Minimum gap between transmitted bytes (ISO 9141 P4 inter-byte time).</summary>
    private const int InterByteDelayMs = 5;

    public bool IsOpen => _port?.IsOpen ?? false;
    public string PortName => _port?.PortName ?? string.Empty;
    public int BaudRate { get; private set; }

    public event EventHandler<KLineTraceEvent>? Trace;

    public void Open(string portName, int baudRate)
    {
        BaudRate = baudRate;
        _port = new SerialPort(portName)
        {
            BaudRate = baudRate,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One,
            Handshake = Handshake.None,
            RtsEnable = false,
            DtrEnable = false,
            ReadTimeout = 1000,
            WriteTimeout = 500
        };
        _port.Open();
        _port.DiscardInBuffer();
        TraceInfo($"Port {portName} opened at {baudRate} baud");
    }

    public void Close()
    {
        if (_port is not null)
            TraceInfo($"Port {_port.PortName} closed");
        _port?.Close();
        _port?.Dispose();
        _port = null;
    }

    public void WriteByte(byte b)
    {
        EnsureOpen();
        Thread.Sleep(InterByteDelayMs);
        _port!.Write([b], 0, 1);
        Trace?.Invoke(this, new KLineTraceEvent(KLineTraceDirection.Transmit, b, null));

        // The K-Line echoes every transmitted byte back into the receiver.
        byte echo;
        try
        {
            echo = ReadByteInternal(EchoTimeoutMs, traceAsEcho: true);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(
                $"No bus echo for transmitted byte 0x{b:X2}. The interface does not " +
                "appear to be connected to the K-Line (check adapter wiring: K-Line " +
                "= pin 1 of the 19-pin socket, ground = pin 2).");
        }
        if (echo != b)
            throw new InvalidOperationException(
                $"Bus echo mismatch: sent 0x{b:X2}, heard 0x{echo:X2}. " +
                "Another device is driving the K-Line (bus collision) or the wiring is faulty.");
    }

    public byte ReadByte(int timeoutMs) => ReadByteInternal(timeoutMs, traceAsEcho: false);

    private byte ReadByteInternal(int timeoutMs, bool traceAsEcho)
    {
        EnsureOpen();
        var waited = Stopwatch.StartNew();
        while (_port!.BytesToRead == 0)
        {
            if (waited.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"K-Line timeout: no byte received within {timeoutMs} ms");
            Thread.Sleep(1);
        }
        byte b = (byte)_port.ReadByte();
        if (!traceAsEcho)
            Trace?.Invoke(this, new KLineTraceEvent(KLineTraceDirection.Receive, b, null));
        return b;
    }

    /// <summary>
    /// Manually transmits one byte at 5 baud using serial port BREAK toggling.
    /// Bit order: start bit (low), D0..D7 (LSB first), stop bit (high); 200 ms per bit.
    ///
    /// BreakState = true  → TX held LOW (space; K-Line pulled to ground)
    /// BreakState = false → TX HIGH (mark; K-Line idles at ~12 V)
    ///
    /// Thread.Sleep is used deliberately — this is a hardware timing requirement.
    /// While BREAK is toggling, the UART receiver sees framing errors and queues
    /// garbage bytes (typically 0x00), so the receive buffer is flushed at the
    /// end of the byte, before the ECU's earliest possible response (W1 ≥ 60 ms
    /// after the stop bit starts).
    /// </summary>
    public void SendByte5Baud(byte b)
    {
        EnsureOpen();
        const int BitPeriodMs = 200;

        TraceInfo($"5-baud init: sending address 0x{b:X2}");

        // Start bit: low
        _port!.BreakState = true;
        Thread.Sleep(BitPeriodMs);

        // 8 data bits, LSB first
        for (int i = 0; i < 8; i++)
        {
            bool bitIsOne = (b & (1 << i)) != 0;
            _port.BreakState = !bitIsOne; // true=low=0, false=high=1
            Thread.Sleep(BitPeriodMs);
        }

        // Stop bit: high (idle)
        _port.BreakState = false;
        Thread.Sleep(BitPeriodMs);

        // Discard the framing-error garbage the break toggling produced. This is
        // safe from eating the ECU's sync byte: W1 (60-300 ms) is measured from
        // the end of the address byte's stop bit, which is exactly now.
        _port.DiscardInBuffer();
        TraceInfo("5-baud init complete, receive buffer flushed");
    }

    public void FlushReceiveBuffer()
    {
        if (_port is null || !_port.IsOpen) return;
        int discarded = _port.BytesToRead;
        _port.DiscardInBuffer();
        if (discarded > 0)
            TraceInfo($"Flushed {discarded} stale byte(s) from receive buffer");
    }

    private void TraceInfo(string message)
        => Trace?.Invoke(this, new KLineTraceEvent(KLineTraceDirection.Info, null, message));

    private void EnsureOpen()
    {
        if (_port is null || !_port.IsOpen)
            throw new InvalidOperationException("K-Line port is not open.");
    }

    public void Dispose() => Close();
}
