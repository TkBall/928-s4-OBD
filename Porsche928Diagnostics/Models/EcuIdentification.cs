namespace Porsche928Diagnostics.Models;

/// <summary>
/// The identification blocks a KWP-71 ECU transmits unprompted after the
/// keyword handshake — typically the Bosch part number and software version
/// as ASCII lines.
/// </summary>
public record EcuIdentification(IReadOnlyList<string> Lines)
{
    public override string ToString() =>
        Lines.Count == 0 ? "No identification received" : string.Join(" | ", Lines);
}
