using FluentAssertions;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Protocol;

public class Kwp71SessionTests : IDisposable
{
    private readonly FakeKwp71Ecu _ecu = new();
    private readonly Kwp71Session _session;

    public Kwp71SessionTests()
    {
        _session = new Kwp71Session(_ecu);
    }

    public void Dispose() => _session.Disconnect();

    [Fact]
    public async Task InitializeAsync_PerformsHandshakeAndCollectsIdentification()
    {
        await _session.InitializeAsync(0x11);

        _session.IsConnected.Should().BeTrue();
        _session.EcuAddress.Should().Be(0x11);
        _ecu.InitAddressReceived.Should().Be(0x11);
        _session.KeyWord1.Should().Be(_ecu.KeyWord1);
        _session.KeyWord2.Should().Be(_ecu.KeyWord2);
        _session.EcuIdentification.Should().ContainSingle()
            .Which.Should().Be("928.617.123.00");
    }

    [Fact]
    public async Task InitializeAsync_ToleratesIso9141StyleAddressConfirmation()
    {
        _ecu.ConfirmAddressIso9141Style = true;

        await _session.InitializeAsync(0x12);

        _session.IsConnected.Should().BeTrue();
        _session.EcuIdentification.Should().ContainSingle();
    }

    [Fact]
    public async Task InitializeAsync_MultipleIdentificationBlocks_AllCollected()
    {
        _ecu.IdentificationBlocks.Add([Kwp71Title.AsciiData, .. "V08.01"u8]);

        await _session.InitializeAsync(0x11);

        _session.EcuIdentification.Should().Equal("928.617.123.00", "V08.01");
    }

    [Fact]
    public async Task RequestAsync_ReturnsResponseBlocksUntilAck()
    {
        _ecu.RequestHandler = (title, _) =>
            title == Kwp71Title.ReadFaultMemory
                ? [[Kwp71Title.FaultCodes, 0x21, 0x04, 0xA0, 0x00, 0x01]]
                : [];

        await _session.InitializeAsync(0x11);
        var blocks = await _session.RequestAsync(Kwp71Title.ReadFaultMemory, []);

        blocks.Should().ContainSingle();
        blocks[0].Title.Should().Be(Kwp71Title.FaultCodes);
        blocks[0].Data.Should().Equal(0x21, 0x04, 0xA0, 0x00, 0x01);
        _ecu.ReceivedRequests.Should().Contain(r => r.Title == Kwp71Title.ReadFaultMemory);
    }

    [Fact]
    public async Task RequestAsync_EcuAcksWithoutData_ReturnsEmptyList()
    {
        await _session.InitializeAsync(0x11);
        var blocks = await _session.RequestAsync(Kwp71Title.ClearFaultMemory, []);

        blocks.Should().BeEmpty();
    }

    [Fact]
    public async Task RequestAsync_EcuNacks_ThrowsNackExceptionAndKeepsSession()
    {
        _ecu.RequestHandler = (title, _) =>
            title == Kwp71Title.ActuatorTest ? [[Kwp71Title.NotAcknowledged]] : [];

        await _session.InitializeAsync(0x11);

        await _session.Invoking(s => s.RequestAsync(Kwp71Title.ActuatorTest, [0x01]))
            .Should().ThrowAsync<Kwp71NackException>();

        _session.IsConnected.Should().BeTrue("a NACK is an application-level refusal, not a transport failure");
    }

    [Fact]
    public async Task RequestAsync_WithoutSession_Throws()
    {
        await _session.Invoking(s => s.RequestAsync(Kwp71Title.ReadFaultMemory, []))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*initialize*");
    }

    [Fact]
    public async Task KeepAlive_ExchangesAckBlocksWhileIdle()
    {
        await _session.InitializeAsync(0x11);
        _ecu.ClearReceivedRequests();

        await Task.Delay(700);

        _ecu.ReceivedRequests.Should().Contain(r => r.Title == Kwp71Title.Acknowledge,
            "the session must keep the block exchange alive or the ECU drops it");
        _session.IsConnected.Should().BeTrue();
    }

    [Fact]
    public async Task Disconnect_StopsSession()
    {
        await _session.InitializeAsync(0x11);
        _session.Disconnect();

        _session.IsConnected.Should().BeFalse();
    }
}
