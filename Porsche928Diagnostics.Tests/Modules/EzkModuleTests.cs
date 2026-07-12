using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

public class EzkModuleTests : ModuleTestBase
{
    private readonly EzkModule _ezk;

    public EzkModuleTests()
    {
        _ezk = new EzkModule(Session);
        Session.EcuAddress.Returns(_ezk.EcuAddress);
    }

    [Fact]
    public void EcuAddress_IsCorrect()
    {
        _ezk.EcuAddress.Should().Be(0x12);
    }

    [Fact]
    public async Task ReadSensorDataAsync_ParsesRpmLoadTempAndCoding()
    {
        // rpm 0x0BB8 = 3000, load 128, temp raw 160 → 160×0.75−40 = 80 °C,
        // coding bit0=1 → Manual, spare, throttle active
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0x0B, 0xB8, 0x80, 0xA0, 0x01, 0x00, 0x01]);

        var data = await _ezk.ReadSensorDataAsync();

        data.EngineRpm.Should().Be(3000);
        data.LoadPercent.Should().BeApproximately(50.2, 0.1);
        data.EngineTemperatureDegC.Should().BeApproximately(80.0, 0.1);
        data.TransmissionCoding.Should().Be("Manual");
        data.ThrottleSignalActive.Should().BeTrue();
    }

    [Fact]
    public async Task ReadKnockCountsAsync_ReturnsEightPerCylinderValues()
    {
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0, 1, 2, 3, 4, 5, 6, 7]);

        var counts = await _ezk.ReadKnockCountsAsync();

        counts.Should().HaveCount(8);
        counts.Should().Equal(0, 1, 2, 3, 4, 5, 6, 7);
    }
}
