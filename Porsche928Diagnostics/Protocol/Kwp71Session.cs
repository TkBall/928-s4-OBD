using System.Text;

namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// KWP-71 (Bosch keyword protocol 71) session with one ECU on the K-Line.
/// This is the block-exchange protocol family spoken by Bosch ECUs of the
/// late 1980s / early 1990s — the era of the 928's LH 2.3, EZK, PSD, RDK,
/// airbag and alarm modules, and of the Bosch KTS 300 ("Hammer") tester.
///
/// Handshake sequence:
///   1. Tester sends the ECU address at 5 baud (bit-banged via BREAK)
///   2. ECU responds with sync byte 0x55 followed by two keyword bytes
///   3. Tester replies with the bitwise complement of keyword 2
///   4. ECU pushes its identification blocks (ASCII part number etc.);
///      the tester acknowledges each one
///   5. From then on, tester and ECU strictly alternate blocks. Every block
///      byte except the 0x03 terminator is individually acknowledged by the
///      receiver echoing its bitwise complement. When idle, ACK blocks are
///      exchanged continuously (keepalive) or the ECU drops the session.
///
/// Some ECUs confirm the address (ISO 9141-2 style, sending ~address) before
/// their first block; this implementation tolerates both behaviours.
///
/// Note: the exact protocol variant of the 928 modules has never been
/// publicly documented (the community tools that speak it are closed
/// source). This implementation follows the publicly documented KWP-71
/// behaviour; use the trace log to validate against the car.
/// </summary>
public sealed class Kwp71Session : IDiagnosticSession
{
    private const byte EndOfBlock = 0x03;

    /// <summary>
    /// The only requests this read-only version sends. Everything else —
    /// actuator tests, RAM writes, clearing fault memory, unknown titles — is
    /// refused in RequestAsync, the single path every module command takes.
    /// </summary>
    private static readonly byte[] ReadOnlyTitles =
        [Kwp71Title.ReadRam, Kwp71Title.ReadFaultMemory, Kwp71Title.ReadAdcChannel];

    // Timing (ms). W-times per ISO 9141 / KWP-71 documentation.
    private const int SyncTimeoutMs = 450;       // W1: ECU sync arrives 60-300 ms after 5-baud address
    private const int KeywordTimeoutMs = 250;    // W2/W3: keyword bytes follow the sync byte
    private const int W4DelayMs = 30;            // pause before the tester sends ~keyword2
    private const int BlockByteTimeoutMs = 500;  // per-byte timeout inside a block
    private const int AckTimeoutMs = 300;        // ECU's complement ack of a tester byte
    private const int FirstBlockTimeoutMs = 1500;// ECU think-time before a response block
    private const int KeepAliveIdleMs = 250;     // idle gap before an ACK exchange is initiated

    private readonly IKLineInterface _interface;
    private readonly SemaphoreSlim _busLock = new(1, 1);
    private readonly List<string> _identification = [];

    private CancellationTokenSource? _keepAliveCts;
    private byte _lastBlockCounter;

    public bool IsConnected { get; private set; }
    public bool IsPortOpen => _interface.IsOpen;
    public byte EcuAddress { get; private set; }
    public byte KeyWord1 { get; private set; }
    public byte KeyWord2 { get; private set; }
    public IReadOnlyList<string> EcuIdentification => _identification;

    public event EventHandler? SessionStateChanged;

    private void RaiseStateChanged() => SessionStateChanged?.Invoke(this, EventArgs.Empty);

    public Kwp71Session(IKLineInterface kLine)
    {
        _interface = kLine;
    }

    public async Task InitializeAsync(byte ecuAddress, CancellationToken ct = default)
    {
        StopKeepAlive();
        bool endPrevious = IsConnected;
        IsConnected = false;

        await _busLock.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                if (endPrevious)
                {
                    // Politely end the previous ECU's session before the
                    // 5-baud init garbles its bus. Best effort — the ECU
                    // also drops the session when the keepalive stops.
                    try { SendBlock(Kwp71Title.EndCommunication, []); }
                    catch { /* proceed with the new init regardless */ }
                }

                EcuAddress = ecuAddress;
                _identification.Clear();
                _lastBlockCounter = 0;

                _interface.FlushReceiveBuffer();

                // Step 1: address at 5 baud (~2 s; flushes break garbage afterwards)
                _interface.SendByte5Baud(ecuAddress);

                // Step 2: sync byte. Scan past any residual noise bytes.
                byte sync = ReadSyncByte();
                if (sync != 0x55)
                    throw new InvalidOperationException(
                        $"Init failed: expected sync byte 0x55, got 0x{sync:X2}. " +
                        "Wrong baud rate is the most common cause — try the other baud setting.");

                KeyWord1 = _interface.ReadByte(KeywordTimeoutMs);
                KeyWord2 = _interface.ReadByte(KeywordTimeoutMs);

                // Step 3: acknowledge with the complement of keyword 2
                Thread.Sleep(W4DelayMs);
                _interface.WriteByte((byte)~KeyWord2);

                // Step 4: the ECU either confirms the address (ISO 9141-2 style,
                // ~address) and/or starts pushing its identification blocks.
                byte first = _interface.ReadByte(FirstBlockTimeoutMs);
                if (first == (byte)~ecuAddress)
                    first = _interface.ReadByte(FirstBlockTimeoutMs);

                var block = ReceiveBlock(first);
                while (block.Title != Kwp71Title.Acknowledge)
                {
                    RecordIdentification(block);
                    SendBlock(Kwp71Title.Acknowledge, []);
                    block = ReceiveBlock(_interface.ReadByte(FirstBlockTimeoutMs));
                }

                IsConnected = true;
            }, ct);
        }
        catch
        {
            IsConnected = false;
            RaiseStateChanged();
            throw;
        }
        finally
        {
            _busLock.Release();
        }

        StartKeepAlive();
        RaiseStateChanged();
    }

    public async Task<IReadOnlyList<Kwp71Block>> RequestAsync(byte title, byte[] data, CancellationToken ct = default)
    {
        if (!ReadOnlyTitles.Contains(title))
            throw new ReadOnlyModeException(title);

        if (!IsConnected)
            throw new InvalidOperationException("No active ECU session — initialize the module first.");

        await _busLock.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                SendBlock(title, data);

                var responses = new List<Kwp71Block>();
                var block = ReceiveBlock(_interface.ReadByte(FirstBlockTimeoutMs));
                while (block.Title != Kwp71Title.Acknowledge)
                {
                    if (block.Title == Kwp71Title.NotAcknowledged)
                        throw new Kwp71NackException(
                            $"ECU rejected request block 0x{title:X2} (NACK). " +
                            "The ECU probably does not support this function.");

                    responses.Add(block);
                    SendBlock(Kwp71Title.Acknowledge, []);
                    block = ReceiveBlock(_interface.ReadByte(FirstBlockTimeoutMs));
                }
                return (IReadOnlyList<Kwp71Block>)responses;
            }, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException
                                   && ex is not Kwp71NackException)
        {
            // Transport-level failure: the strict block alternation is broken,
            // so the session with this ECU is gone.
            DropSession();
            throw;
        }
        finally
        {
            _busLock.Release();
        }
    }

    public async Task EndSessionAsync()
    {
        StopKeepAlive();
        if (!IsConnected) return;

        await _busLock.WaitAsync();
        try
        {
            await Task.Run(() => SendBlock(Kwp71Title.EndCommunication, []));
        }
        catch
        {
            // Best effort — the ECU also times the session out on its own.
        }
        finally
        {
            IsConnected = false;
            _busLock.Release();
            RaiseStateChanged();
        }
    }

    public void Disconnect()
    {
        StopKeepAlive();
        IsConnected = false;
        RaiseStateChanged();
    }

    // ---- Block transport -------------------------------------------------

    /// <summary>
    /// Sends one block. Every byte except the terminator must be acknowledged
    /// by the ECU with its bitwise complement.
    /// </summary>
    private void SendBlock(byte title, byte[] data)
    {
        byte length = (byte)(data.Length + 3); // counter + title + data + terminator
        byte counter = (byte)(_lastBlockCounter + 1);

        WriteWithAck(length);
        WriteWithAck(counter);
        WriteWithAck(title);
        foreach (var b in data)
            WriteWithAck(b);
        _interface.WriteByte(EndOfBlock); // terminator is not acknowledged

        _lastBlockCounter = counter;
    }

    /// <summary>
    /// Receives one block given its already-read length byte. Every received
    /// byte except the terminator is acknowledged with its bitwise complement.
    /// </summary>
    private Kwp71Block ReceiveBlock(byte length)
    {
        if (length < 3 || length > 128)
            throw new InvalidOperationException(
                $"Implausible block length 0x{length:X2} from ECU — protocol mismatch " +
                "(check the trace log and baud rate).");

        _interface.WriteByte((byte)~length);

        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
        {
            bytes[i] = _interface.ReadByte(BlockByteTimeoutMs);
            if (i < length - 1)
                _interface.WriteByte((byte)~bytes[i]);
        }

        if (bytes[length - 1] != EndOfBlock)
            throw new InvalidOperationException(
                $"Block from ECU did not end with 0x03 (got 0x{bytes[length - 1]:X2}).");

        _lastBlockCounter = bytes[0];
        return new Kwp71Block(bytes[0], bytes[1], bytes[2..(length - 1)]);
    }

    private void WriteWithAck(byte b)
    {
        _interface.WriteByte(b);
        byte ack = _interface.ReadByte(AckTimeoutMs);
        if (ack != (byte)~b)
            throw new InvalidOperationException(
                $"ECU acknowledge error: sent 0x{b:X2}, expected ack 0x{(byte)~b:X2}, got 0x{ack:X2}.");
    }

    /// <summary>
    /// Reads until the 0x55 sync byte appears, tolerating residual noise
    /// bytes, within the overall W1 window.
    /// </summary>
    private byte ReadSyncByte()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        byte b = _interface.ReadByte(SyncTimeoutMs);
        while (b != 0x55 && waited.ElapsedMilliseconds < SyncTimeoutMs)
        {
            int remaining = (int)(SyncTimeoutMs - waited.ElapsedMilliseconds);
            b = _interface.ReadByte(Math.Max(remaining, 1));
        }
        return b;
    }

    private void RecordIdentification(Kwp71Block block)
    {
        if (block.Title == Kwp71Title.AsciiData)
        {
            string text = Encoding.ASCII.GetString(block.Data).Trim('\0', ' ');
            if (text.Length > 0)
                _identification.Add(text);
        }
        else
        {
            _identification.Add(
                $"[0x{block.Title:X2}] {BitConverter.ToString(block.Data)}");
        }
    }

    // ---- Keepalive ---------------------------------------------------------

    private void StartKeepAlive()
    {
        var cts = new CancellationTokenSource();
        _keepAliveCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested && IsConnected)
            {
                try
                {
                    await Task.Delay(KeepAliveIdleMs, token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                {
                    return;
                }

                if (!_busLock.Wait(0))
                    continue; // a real request is on the bus — that counts as activity

                bool failed = false;
                try
                {
                    SendBlock(Kwp71Title.Acknowledge, []);
                    var block = ReceiveBlock(_interface.ReadByte(FirstBlockTimeoutMs));
                    while (block.Title != Kwp71Title.Acknowledge)
                    {
                        // Unsolicited data block — acknowledge and keep going.
                        SendBlock(Kwp71Title.Acknowledge, []);
                        block = ReceiveBlock(_interface.ReadByte(FirstBlockTimeoutMs));
                    }
                }
                catch
                {
                    failed = true;
                }
                finally
                {
                    _busLock.Release();
                }

                if (failed)
                {
                    if (!token.IsCancellationRequested)
                        DropSessionFromKeepAlive(cts);
                    return;
                }
            }
        });
    }

    private void StopKeepAlive()
    {
        var cts = Interlocked.Exchange(ref _keepAliveCts, null);
        cts?.Cancel();
        cts?.Dispose();
    }

    /// <summary>Session teardown from the request path (transport failure).</summary>
    private void DropSession()
    {
        if (!IsConnected) return;
        IsConnected = false;
        StopKeepAlive();
        RaiseStateChanged();
    }

    /// <summary>
    /// Session teardown from a dying keepalive. Only proceeds if that
    /// keepalive is still the current one — a concurrent re-initialisation
    /// may already have replaced it, and cancelling the replacement's CTS
    /// would kill the new session's keepalive.
    /// </summary>
    private void DropSessionFromKeepAlive(CancellationTokenSource owner)
    {
        var current = Interlocked.CompareExchange(ref _keepAliveCts, null, owner);
        if (!ReferenceEquals(current, owner))
            return;
        owner.Cancel();
        owner.Dispose();

        if (!IsConnected) return;
        IsConnected = false;
        RaiseStateChanged();
    }
}
