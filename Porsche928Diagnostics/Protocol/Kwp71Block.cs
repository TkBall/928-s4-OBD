namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// One KWP-71 block as exchanged with an ECU, excluding the transport
/// bookkeeping (length byte, byte-wise complement acknowledgements, and the
/// 0x03 end-of-block terminator).
///
/// Wire layout: [length] [counter] [title] [data...] [0x03]
/// where length counts every byte after the length byte itself, including
/// the terminator (i.e. length = data.Length + 3).
/// KWP-71 blocks carry no checksum — integrity comes from the byte-wise
/// complement handshake.
/// </summary>
public sealed record Kwp71Block(byte Counter, byte Title, byte[] Data)
{
    public override string ToString() =>
        $"Block #{Counter}: title 0x{Title:X2}, {Data.Length} data byte(s)";
}

/// <summary>
/// KWP-71 block titles. Request titles (tester → ECU) and response titles
/// (ECU → tester) from the Bosch KWP-71 family as publicly documented for
/// ECUs of this era. The Porsche 928 modules have never had their diagnostic
/// protocol publicly documented, so treat any title beyond the well-known
/// core set (ACK / read faults / clear faults / end) as an assumption to be
/// validated against the car with the trace log.
/// </summary>
public static class Kwp71Title
{
    // Tester → ECU requests
    public const byte ReadRam = 0x01;
    public const byte WriteRam = 0x02;
    public const byte ActuatorTest = 0x04;
    public const byte ClearFaultMemory = 0x05;
    public const byte EndCommunication = 0x06;
    public const byte ReadFaultMemory = 0x07;
    public const byte ReadAdcChannel = 0x08;
    public const byte Acknowledge = 0x09;

    // ECU → tester responses
    public const byte NotAcknowledged = 0x0A;
    public const byte AsciiData = 0xF6;
    public const byte RamContent = 0xFB;
    public const byte FaultCodes = 0xFC;
    public const byte AdcValue = 0xFD;
}
