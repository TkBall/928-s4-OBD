namespace Porsche928Diagnostics.Protocol;

/// <summary>Outcome of one 5-baud probe during a bus scan.</summary>
public sealed record BusScanResult(
    byte Address,
    bool Responded,
    string? Identification,
    byte? KeyWord1,
    byte? KeyWord2,
    string? Error)
{
    public string AddressHex => $"0x{Address:X2}";

    public string KeywordsHex => KeyWord1 is byte k1 && KeyWord2 is byte k2
        ? $"0x{k1:X2} 0x{k2:X2}" : "";

    public string StatusText => Responded
        ? "RESPONDED"
        : Error is null ? "silent" : $"error: {Error}";
}

/// <summary>
/// Discovers which ECU addresses are alive on the K-Line by attempting a
/// 5-baud init on each candidate. An unused address simply never answers —
/// probing it is harmless (this is exactly what the factory tester's address
/// selection does). A responder's unprompted identification blocks (Bosch
/// part number) reveal which module answered.
///
/// Real-world timing: each probe costs ~2 s of 5-baud clocking plus, on
/// silence, the sync timeout — a curated candidate list takes a couple of
/// minutes, the full range under ten.
/// </summary>
public sealed class BusScanner(IDiagnosticSession session)
{
    /// <summary>
    /// The six assumed 928 addresses plus other addresses Bosch testers of
    /// the era used, worth probing before resorting to a full sweep.
    /// </summary>
    public static readonly IReadOnlyList<byte> DefaultCandidates =
        [0x01, 0x02, 0x03, 0x10, 0x11, 0x12, 0x13, 0x14, 0x28, 0x30, 0x40, 0x45, 0x53, 0x61];

    /// <summary>Every probeable address, for the exhaustive sweep.</summary>
    public static IEnumerable<byte> FullRange =>
        Enumerable.Range(0x01, 0x7F).Select(a => (byte)a);

    public async Task<IReadOnlyList<BusScanResult>> ScanAsync(
        IEnumerable<byte> addresses,
        IProgress<BusScanResult>? progress = null,
        CancellationToken ct = default)
    {
        var results = new List<BusScanResult>();
        try
        {
            foreach (byte address in addresses)
            {
                ct.ThrowIfCancellationRequested();

                BusScanResult result;
                try
                {
                    await session.InitializeAsync(address, ct);
                    result = new BusScanResult(
                        address,
                        Responded: true,
                        Identification: string.Join(" | ", session.EcuIdentification),
                        session.KeyWord1,
                        session.KeyWord2,
                        Error: null);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (TimeoutException)
                {
                    // Silence — nobody home at this address. Expected, not an error.
                    result = new BusScanResult(address, false, null, null, null, null);
                }
                catch (Exception ex)
                {
                    // Something answered but the handshake failed (e.g. wrong
                    // baud rate garbling the sync byte) — worth investigating.
                    result = new BusScanResult(address, false, null, null, null, ex.Message);
                }

                results.Add(result);
                progress?.Report(result);
            }
        }
        finally
        {
            // Reconnaissance must not leave an ECU session running.
            await session.EndSessionAsync();
        }
        return results;
    }
}
