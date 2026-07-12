using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

public class AirbagModuleTests : ModuleTestBase
{
    private readonly AirbagModule _airbag;

    public AirbagModuleTests()
    {
        _airbag = new AirbagModule(Session);
        Session.EcuAddress.Returns(_airbag.EcuAddress);
    }

    [Fact]
    public void EcuAddress_IsCorrect()
    {
        _airbag.EcuAddress.Should().Be(0x40);
    }

    [Fact]
    public async Task ReadAirbagDataAsync_ParsesDowntimeAndCrashFlags()
    {
        // Downtime 0x000E10 = 3600 s = 1 h; crash byte 0x01 = driver bag fired
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0x00, 0x0E, 0x10, 0x01]);

        var data = await _airbag.ReadAirbagDataAsync();

        data.DowntimeClock.Should().Be(TimeSpan.FromHours(1));
        data.CrashEventRecorded.Should().BeTrue();
        data.DriverBagFired.Should().BeTrue();
        data.PassengerBagFired.Should().BeFalse();
        data.SeatbeltPretensionerFired.Should().BeFalse();
    }

    [Fact]
    public async Task ReadAirbagDataAsync_NoCrash_AllFlagsFalse()
    {
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0x00, 0x00, 0x3C, 0x00]);

        var data = await _airbag.ReadAirbagDataAsync();

        data.DowntimeClock.Should().Be(TimeSpan.FromSeconds(60));
        data.CrashEventRecorded.Should().BeFalse();
    }

    [Fact]
    public async Task ReadAirbagDataAsync_CrashRecordedWithoutDeployment()
    {
        // The ECU records hard decelerations even when the firing threshold
        // was not met — crash-recorded must be representable with nothing
        // fired (assumed bit 3 of the crash byte).
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0x00, 0x00, 0x3C, 0x08]);

        var data = await _airbag.ReadAirbagDataAsync();

        data.CrashEventRecorded.Should().BeTrue();
        data.DriverBagFired.Should().BeFalse();
        data.PassengerBagFired.Should().BeFalse();
        data.SeatbeltPretensionerFired.Should().BeFalse();
    }
}
