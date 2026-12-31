namespace Porsche928Diagnostics.Models;

/// <summary>
/// One stored fault: the raw bytes and the ECU they came from (its protocol
/// map key, e.g. "LH"). The same bytes can mean different things on
/// different ECUs, so a code is never described without its module.
/// </summary>
public record DiagnosticTroubleCode(string Module, byte RawByte1, byte RawByte2)
{
    public string Code => $"{RawByte1:X2}{RawByte2:X2}";
    public string Description => KnownDtcDescriptions.TryGet(Module, RawByte1, RawByte2);
    public override string ToString() => $"DTC {Code}: {Description}";
}

/// <summary>
/// Fault descriptions learned on the car (Discovery tab, fault code capture).
/// There is no built-in table: the 928's fault-code byte values have never
/// been publicly documented, so anything not learned shows its raw bytes.
/// </summary>
public static class KnownDtcDescriptions
{
    private static IReadOnlyDictionary<(string, byte, byte), string>? _learned;

    /// <summary>Installs the descriptions from the protocol map; pass null to clear.</summary>
    public static void SetLearned(IReadOnlyDictionary<(string, byte, byte), string>? learned)
        => _learned = learned;

    public static string TryGet(string module, byte b1, byte b2)
        => _learned is not null && _learned.TryGetValue((module, b1, b2), out var description)
            ? description
            : "meaning not known yet";
}
