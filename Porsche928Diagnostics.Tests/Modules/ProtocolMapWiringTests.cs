using FluentAssertions;
using NSubstitute;
using Porsche928Diagnostics.Models;
using Porsche928Diagnostics.Modules;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Modules;

/// <summary>
/// Modules must read their 928-specific numbers through the protocol map so
/// on-car discoveries take effect immediately — no rebuild, no restart.
/// </summary>
public class ProtocolMapWiringTests : ModuleTestBase
{
    private readonly ProtocolMap _map = new();

    [Fact]
    public void EcuAddress_ComesFromMapOverride()
    {
        _map.SetAddress("LH", 0x7A, verified: true);
        var lh = new LhModule(Session, _map);

        lh.EcuAddress.Should().Be(0x7A);
    }

    [Fact]
    public void EcuAddress_WithoutOverride_UsesCompiledDefault()
    {
        var lh = new LhModule(Session, _map);

        lh.EcuAddress.Should().Be(0x11);
    }

    [Fact]
    public async Task AdcChannel_ComesFromMapOverride()
    {
        _map.SetValue("LH", "adc.batteryVoltage", 0x09, verified: true);
        var lh = new LhModule(Session, _map);
        Session.EcuAddress.Returns(lh.EcuAddress);
        OnRequest(Kwp71Title.ReadAdcChannel, Kwp71Title.AdcValue, [0x80]);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, [0x01]);

        await lh.ReadActualValuesAsync();

        await Session.Received().RequestAsync(
            Kwp71Title.ReadAdcChannel,
            Arg.Is<byte[]>(d => d[0] == 0x09), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ActuatorChannel_ComesFromMapOverride()
    {
        _map.SetValue("LH", "actuator.tankVentValve", 0x0C, verified: true);
        var lh = new LhModule(Session, _map);
        Session.EcuAddress.Returns(lh.EcuAddress);
        OnRequestAckOnly(Kwp71Title.ActuatorTest);

        await lh.ActivateDriveLinkAsync(LhDriveLink.TankVentValve);

        await Session.Received(1).RequestAsync(
            Kwp71Title.ActuatorTest,
            Arg.Is<byte[]>(d => d[0] == 0x0C), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RamAddress_ComesFromMapOverride()
    {
        _map.SetValue("EZK", "ram.knockCounts", 0x0072, verified: true);
        var ezk = new EzkModule(Session, _map);
        Session.EcuAddress.Returns(ezk.EcuAddress);
        OnRequest(Kwp71Title.ReadRam, Kwp71Title.RamContent, new byte[8]);

        await ezk.ReadKnockCountsAsync();

        await Session.Received(1).RequestAsync(
            Kwp71Title.ReadRam,
            Arg.Is<byte[]>(d => d[1] == 0x00 && d[2] == 0x72), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void EveryModule_ExposesAMapKey()
    {
        var modules = new BaseEcuModule[]
        {
            new LhModule(Session, _map), new EzkModule(Session, _map),
            new PsdModule(Session, _map), new RdkModule(Session, _map),
            new AirbagModule(Session, _map), new AlarmModule(Session, _map),
        };

        modules.Select(m => m.MapKey).Should().BeEquivalentTo(
            ["LH", "EZK", "PSD", "RDK", "AIRBAG", "ALARM"]);
    }

    [Fact]
    public void FaultCodeOverlay_TakesPrecedenceOverCompiledTable()
    {
        try
        {
            KnownDtcDescriptions.SetOverlay(new Dictionary<(byte, byte), string>
            {
                [((byte)0x11, (byte)0x11)] = "MAF — verified on car 2026-07-12",
                [((byte)0x77, (byte)0x01)] = "New code discovered by provocation",
            });

            new DiagnosticTroubleCode(0x11, 0x11).Description
                .Should().Be("MAF — verified on car 2026-07-12");
            new DiagnosticTroubleCode(0x77, 0x01).Description
                .Should().Be("New code discovered by provocation");
            new DiagnosticTroubleCode(0x44, 0x11).Description
                .Should().Be("Vehicle speed signal missing", "non-overlaid codes keep the compiled description");
        }
        finally
        {
            KnownDtcDescriptions.SetOverlay(null);
        }
    }
}
