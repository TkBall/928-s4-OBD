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
        var blocks = await _session.RequestAsync(Kwp71Title.ReadFaultMemory, []);

        blocks.Should().BeEmpty();
    }

    [Fact]
    public async Task RequestAsync_EcuNacks_ThrowsNackExceptionAndKeepsSession()
    {
        _ecu.RequestHandler = (title, _) =>
            title == Kwp71Title.ReadAdcChannel ? [[Kwp71Title.NotAcknowledged]] : [];

        await _session.InitializeAsync(0x11);

        await _session.Invoking(s => s.RequestAsync(Kwp71Title.ReadAdcChannel, [0x01]))
            .Should().ThrowAsync<Kwp71NackException>();

        _session.IsConnected.Should().BeTrue("a NACK is an application-level refusal, not a transport failure");
    }

    [Theory]
    [InlineData(Kwp71Title.WriteRam)]
    [InlineData(Kwp71Title.ActuatorTest)]
    [InlineData(Kwp71Title.ClearFaultMemory)]
    [InlineData((byte)0x1A)] // write EEPROM in other KWP-71 ECUs — unknown titles are refused too
    public async Task RequestAsync_NotReadOnly_IsRefusedBeforeAnythingIsSent(byte title)
    {
        await _session.InitializeAsync(0x11);

        await _session.Invoking(s => s.RequestAsync(title, [0x01]))
            .Should().ThrowAsync<ReadOnlyModeException>();

        // Wait for a keepalive so a leaked request would have had time to arrive.
        await Task.Delay(400);
        _ecu.ReceivedRequests.Should().OnlyContain(r => r.Title == Kwp71Title.Acknowledge);
        _session.IsConnected.Should().BeTrue("refusing a request must not end the session");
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

    [Fact]
    public async Task InitializeAsync_EndsPreviousSessionPolitely()
    {
        await _session.InitializeAsync(0x11);
        _ecu.ClearReceivedRequests();

        await _session.InitializeAsync(0x12);

        _ecu.ReceivedRequests.Should().Contain(r => r.Title == Kwp71Title.EndCommunication,
            "the previous ECU deserves an end-communication block, not keepalive starvation");
        _session.IsConnected.Should().BeTrue();
        _session.EcuAddress.Should().Be(0x12);
    }

    [Fact]
    public async Task EndSessionAsync_SendsEndCommunicationAndDisconnects()
    {
        await _session.InitializeAsync(0x11);
        _ecu.ClearReceivedRequests();

        await _session.EndSessionAsync();

        _ecu.ReceivedRequests.Should().Contain(r => r.Title == Kwp71Title.EndCommunication);
        _session.IsConnected.Should().BeFalse();
    }

    [Fact]
    public async Task SessionStateChanged_RaisedOnInitializeAndDisconnect()
    {
        int raised = 0;
        _session.SessionStateChanged += (_, _) => Interlocked.Increment(ref raised);

        await _session.InitializeAsync(0x11);
        raised.Should().BeGreaterThan(0, "a successful init changes the session state");

        int afterInit = raised;
        _session.Disconnect();
        raised.Should().BeGreaterThan(afterInit, "disconnecting changes the session state");
    }

    [Fact]
    public async Task SessionStateChanged_RaisedWhenKeepaliveDies()
    {
        await _session.InitializeAsync(0x11);

        var dropped = new TaskCompletionSource();
        _session.SessionStateChanged += (_, _) =>
        {
            if (!_session.IsConnected) dropped.TrySetResult();
        };

        _ecu.FailAllIo = true; // bus goes silent mid-session

        var winner = await Task.WhenAny(dropped.Task, Task.Delay(5000));
        winner.Should().Be(dropped.Task,
            "a keepalive failure must drop the session and notify subscribers");
        _session.IsConnected.Should().BeFalse();
    }
}
