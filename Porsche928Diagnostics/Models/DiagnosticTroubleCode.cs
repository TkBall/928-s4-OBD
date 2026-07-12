namespace Porsche928Diagnostics.Models;

public record DiagnosticTroubleCode(byte RawByte1, byte RawByte2)
{
    public string Code => $"{RawByte1:X2}{RawByte2:X2}";
    public string Description => KnownDtcDescriptions.TryGet(RawByte1, RawByte2);
    public override string ToString() => $"DTC {Code}: {Description}";
}

/// <summary>
/// Maps DTC byte pairs to human-readable descriptions. This table mirrors the
/// fault code reference in README §12 and must stay in sync with it.
///
/// UNVERIFIED: the 928's fault-code byte values have never been publicly
/// documented — these are placeholder mappings to be confirmed against the
/// car (the workshop manual's flash codes use the same underlying fault
/// numbering). Codes not in this table display their raw hex bytes.
/// </summary>
public static class KnownDtcDescriptions
{
    private static readonly Dictionary<(byte, byte), string> _map = new()
    {
        { (0x11, 0x11), "Air mass meter signal missing or out of range" },
        { (0x11, 0x12), "Air mass meter signal implausible" },
        { (0x12, 0x11), "Throttle position sensor — idle contact fault" },
        { (0x12, 0x12), "Throttle position sensor — WOT contact fault" },
        { (0x13, 0x11), "Engine temperature sensor (NTC) — signal missing" },
        { (0x13, 0x12), "Engine temperature sensor — signal implausible" },
        { (0x14, 0x11), "Lambda sensor — signal missing" },
        { (0x14, 0x12), "Lambda sensor — no switching activity (control loop open)" },
        { (0x21, 0x11), "Ignition timing — knock detected bank 1" },
        { (0x21, 0x12), "Ignition timing — knock detected bank 2" },
        { (0x22, 0x11), "Crankshaft position sensor — signal missing" },
        { (0x23, 0x11), "Camshaft sensor — signal missing" },
        { (0x31, 0x11), "Idle stabilizer valve — electrical fault" },
        { (0x32, 0x11), "Tank vent valve — electrical fault" },
        { (0x33, 0x11), "Resonance flap — electrical fault" },
        { (0x41, 0x11), "EZK/LH synchronisation signal fault" },
        { (0x44, 0x11), "Vehicle speed signal missing" },
    };

    private static IReadOnlyDictionary<(byte, byte), string>? _overlay;

    /// <summary>
    /// Installs descriptions from the protocol map (on-car discoveries).
    /// Overlay entries win over the compiled table; pass null to clear.
    /// </summary>
    public static void SetOverlay(IReadOnlyDictionary<(byte, byte), string>? overlay)
        => _overlay = overlay;

    public static string TryGet(byte b1, byte b2)
    {
        if (_overlay is not null && _overlay.TryGetValue((b1, b2), out var custom))
            return custom;
        return _map.TryGetValue((b1, b2), out var desc) ? desc : "Unknown fault code";
    }
}
