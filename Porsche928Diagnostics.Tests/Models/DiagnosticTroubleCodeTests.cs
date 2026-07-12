using FluentAssertions;
using Porsche928Diagnostics.Models;

namespace Porsche928Diagnostics.Tests.Models;

public class DiagnosticTroubleCodeTests
{
    // The in-app descriptions must match the README §12 fault code reference —
    // users compare the screen against that table.
    [Theory]
    [InlineData(0x11, 0x11, "Air mass meter signal missing or out of range")]
    [InlineData(0x12, 0x12, "Throttle position sensor — WOT contact fault")]
    [InlineData(0x14, 0x12, "Lambda sensor — no switching activity (control loop open)")]
    [InlineData(0x21, 0x12, "Ignition timing — knock detected bank 2")]
    [InlineData(0x41, 0x11, "EZK/LH synchronisation signal fault")]
    [InlineData(0x44, 0x11, "Vehicle speed signal missing")]
    public void KnownCodes_MatchReadmeReferenceTable(byte b1, byte b2, string expected)
    {
        new DiagnosticTroubleCode(b1, b2).Description.Should().Be(expected);
    }

    [Fact]
    public void UnknownCode_StillShowsRawHexBytes()
    {
        var dtc = new DiagnosticTroubleCode(0xAB, 0xCD);

        dtc.Code.Should().Be("ABCD");
        dtc.ToString().Should().Contain("ABCD");
    }
}
