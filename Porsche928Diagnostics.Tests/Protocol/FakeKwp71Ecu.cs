using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Protocol;

/// <summary>
/// An in-memory ECU that speaks the server side of KWP-71 through the
/// IKLineInterface contract, including the byte-wise complement handshake.
/// Note: IKLineInterface.WriteByte consumes the physical bus echo itself, so
/// this fake only ever sees/queues genuine "other side" bytes.
/// </summary>
public sealed class FakeKwp71Ecu : IKLineInterface
{
    private enum State
    {
        Idle,                 // waiting for 5-baud address
        AwaitingKeywordAck,   // sent 0x55 KB1 KB2, waiting for ~KB2
        ReceivingTesterBlock, // collecting tester block bytes, acking each
        SendingEcuBlock       // sent a block byte, waiting for the tester's complement ack
    }

    private readonly Queue<byte> _rx = new();          // bytes waiting for the session to read
    private readonly List<byte> _testerBlock = [];     // tester block under reception
    private readonly Queue<byte[]> _pendingBlocks = new(); // ECU blocks queued to send: [title, data...]
    private byte[] _sendingBlock = [];                 // wire bytes of block being sent
    private int _sendIndex;
    private State _state = State.Idle;
    private int _testerBlockLength = -1;
    private byte _lastCounter;

    public byte KeyWord1 { get; set; } = 0x6B;
    public byte KeyWord2 { get; set; } = 0x8F;
    public byte? InitAddressReceived { get; private set; }

    /// <summary>Simulates the bus going dead: all reads and writes time out.</summary>
    public bool FailAllIo { get; set; }

    /// <summary>
    /// When set, only these 5-baud addresses answer the init; others stay
    /// silent (as an unused address does on the real bus).
    /// </summary>
    public HashSet<byte>? RespondToAddresses { get; set; }
    public bool ConfirmAddressIso9141Style { get; set; } // also send ~address before first block
    public List<byte[]> IdentificationBlocks { get; } = [[Kwp71Title.AsciiData, .. "928.617.123.00"u8]];

    private readonly List<(byte Title, byte[] Data)> _receivedRequests = [];

    /// <summary>Thread-safe snapshot — the keepalive loop appends concurrently.</summary>
    public IReadOnlyList<(byte Title, byte[] Data)> ReceivedRequests
    {
        get { lock (_rx) return _receivedRequests.ToList(); }
    }

    public void ClearReceivedRequests()
    {
        lock (_rx) _receivedRequests.Clear();
    }

    /// <summary>Maps a tester request block to the ECU's response blocks (before the trailing ACK).</summary>
    public Func<byte, byte[], List<byte[]>> RequestHandler { get; set; } = (_, _) => [];

    public bool IsOpen => true;
    public string PortName => "FAKE";
    public int BaudRate => 9600;
    public event EventHandler<KLineTraceEvent>? Trace { add { } remove { } }

    public void Open(string portName, int baudRate) { }
    public void Close() { }
    public void Dispose() { }
    public void FlushReceiveBuffer() => _rx.Clear();

    public void SendByte5Baud(byte b)
    {
        InitAddressReceived = b;
        _rx.Clear();
        if (RespondToAddresses is not null && !RespondToAddresses.Contains(b))
        {
            _state = State.Idle; // nobody home at this address
            return;
        }
        _rx.Enqueue(0x55);
        _rx.Enqueue(KeyWord1);
        _rx.Enqueue(KeyWord2);
        _state = State.AwaitingKeywordAck;
    }

    public byte ReadByte(int timeoutMs)
    {
        lock (_rx)
        {
            if (FailAllIo)
                throw new TimeoutException("FakeKwp71Ecu: bus dead (FailAllIo)");
            if (_rx.Count == 0)
                throw new TimeoutException("FakeKwp71Ecu: no byte queued");
            return _rx.Dequeue();
        }
    }

    public void WriteByte(byte b)
    {
        lock (_rx)
        {
            if (FailAllIo)
                throw new TimeoutException("FakeKwp71Ecu: bus dead (FailAllIo)");
            switch (_state)
            {
                case State.AwaitingKeywordAck:
                    if (b != (byte)~KeyWord2)
                        throw new InvalidOperationException(
                            $"FakeKwp71Ecu: expected keyword ack 0x{(byte)~KeyWord2:X2}, got 0x{b:X2}");
                    if (ConfirmAddressIso9141Style && InitAddressReceived is byte addr)
                        _rx.Enqueue((byte)~addr);
                    foreach (var id in IdentificationBlocks)
                        _pendingBlocks.Enqueue(id);
                    _pendingBlocks.Enqueue([Kwp71Title.Acknowledge]);
                    BeginSendingNextBlock();
                    break;

                case State.SendingEcuBlock:
                    byte expected = (byte)~_sendingBlock[_sendIndex - 1];
                    if (b != expected)
                        throw new InvalidOperationException(
                            $"FakeKwp71Ecu: expected ack 0x{expected:X2} for block byte, got 0x{b:X2}");
                    PushNextBlockByte();
                    break;

                case State.ReceivingTesterBlock:
                    AcceptTesterByte(b);
                    break;

                default:
                    throw new InvalidOperationException($"FakeKwp71Ecu: unexpected write 0x{b:X2} in state {_state}");
            }
        }
    }

    private void AcceptTesterByte(byte b)
    {
        _testerBlock.Add(b);
        if (_testerBlockLength < 0)
            _testerBlockLength = b; // first byte is the length

        bool isLast = _testerBlock.Count == _testerBlockLength + 1;
        if (!isLast)
        {
            _rx.Enqueue((byte)~b); // complement-ack every byte except the terminator
            return;
        }

        // Full block received: [len][counter][title][data...][0x03]
        if (_testerBlock[^1] != 0x03)
            throw new InvalidOperationException("FakeKwp71Ecu: tester block did not end in 0x03");

        _lastCounter = _testerBlock[1];
        byte title = _testerBlock[2];
        byte[] data = _testerBlock.Skip(3).Take(_testerBlock.Count - 4).ToArray();
        _testerBlock.Clear();
        _testerBlockLength = -1;

        // A fresh request means the tester abandoned the previous exchange
        // (it never ACK-drains after a NACK, for instance). A real ECU
        // answers each new request fresh — drop any stale queued blocks.
        if (title != Kwp71Title.Acknowledge)
            _pendingBlocks.Clear();

        if (_pendingBlocks.Count == 0)
        {
            _receivedRequests.Add((title, data));
            foreach (var response in RequestHandler(title, data))
                _pendingBlocks.Enqueue(response);
            _pendingBlocks.Enqueue([Kwp71Title.Acknowledge]);
        }

        BeginSendingNextBlock();
    }

    private void BeginSendingNextBlock()
    {
        var block = _pendingBlocks.Dequeue();
        byte title = block[0];
        byte[] data = block[1..];

        _sendingBlock = new byte[data.Length + 4];
        _sendingBlock[0] = (byte)(data.Length + 3);
        _sendingBlock[1] = ++_lastCounter;
        _sendingBlock[2] = title;
        data.CopyTo(_sendingBlock, 3);
        _sendingBlock[^1] = 0x03;
        _sendIndex = 0;

        _state = State.SendingEcuBlock;
        PushNextBlockByte();
    }

    private void PushNextBlockByte()
    {
        _rx.Enqueue(_sendingBlock[_sendIndex]);
        _sendIndex++;
        if (_sendIndex == _sendingBlock.Length)
        {
            // Terminator needs no ack — the tester's next write starts its own block.
            _state = State.ReceivingTesterBlock;
        }
    }
}
