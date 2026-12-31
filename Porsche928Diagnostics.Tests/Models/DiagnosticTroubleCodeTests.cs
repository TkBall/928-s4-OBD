using FluentAssertions;
using Porsche928Diagnostics.Models;

namespace Porsche928Diagnostics.Tests.Models;

public class DiagnosticTroubleCodeTests
{
    [Fact]
    public void CodeNotLearned_ShowsRawBytesAndNoMeaning()
    {
        var dtc = new DiagnosticTroubleCode("LH", 0x11, 0x12);

        dtc.Code.Should().Be("1112");
        dtc.ToString().Should().Be("DTC 1112: meaning not known yet");
    }
}
