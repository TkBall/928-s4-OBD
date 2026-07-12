using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

public class RdkModuleTests : ModuleTestBase
{
    private readonly RdkModule _rdk;

    public RdkModuleTests()
    {
        _rdk = new RdkModule(Session);
        Session.EcuAddress.Returns(_rdk.EcuAddress);
    }

    [Fact]
    public void EcuAddress_IsCorrect()
    {
        _rdk.EcuAddress.Should().Be(0x30);
    }

    [Fact]
    public async Task ReadSensorDataAsync_ParsesPressureSwitchBitField()
    {
        // Switch byte 0x05: FL(0) and RL(2) closed = OK; FR(1), RR(3) open
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent,
            [0x05, 0x01, 0x00, 0x00, 0x00, 0x00]);

        var data = await _rdk.ReadSensorDataAsync();

        data.PressureSwitchStates[0].Should().BeTrue();  // FL OK
        data.PressureSwitchStates[1].Should().BeFalse(); // FR low
        data.PressureSwitchStates[2].Should().BeTrue();  // RL OK
        data.PressureSwitchStates[3].Should().BeFalse(); // RR low
        data.HfReceiverActive.Should().BeTrue();
    }
}
