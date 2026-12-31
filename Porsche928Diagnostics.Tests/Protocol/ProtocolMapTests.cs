using FluentAssertions;
using Porsche928Diagnostics.Protocol;

namespace Porsche928Diagnostics.Tests.Protocol;

/// <summary>
/// The protocol map turns every 928-specific assumption (ECU addresses,
/// ADC/RAM/actuator numbers, fault-code meanings) into editable data with
/// provenance, so corrections discovered on the car need no rebuild.
/// </summary>
public class ProtocolMapTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"protocol-map-test-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }

    [Fact]
    public void GetByte_NoOverride_ReturnsFallback()
    {
        var map = new ProtocolMap();

        map.GetByte("LH", "adc.batteryVoltage", 0x01).Should().Be(0x01);
    }

    [Fact]
    public void SetValue_OverridesFallback()
    {
        var map = new ProtocolMap();
        map.SetValue("LH", "adc.batteryVoltage", 0x07, verified: true);

        map.GetByte("LH", "adc.batteryVoltage", 0x01).Should().Be(0x07);
    }

    [Fact]
    public void GetAddress_And_SetAddress_RoundTrip()
    {
        var map = new ProtocolMap();
        map.GetAddress("LH", 0x11).Should().Be(0x11);

        map.SetAddress("LH", 0x7A, verified: true);

        map.GetAddress("LH", 0x11).Should().Be(0x7A);
    }

    [Fact]
    public void SaveAndLoad_PreservesOverridesAndProvenance()
    {
        var map = new ProtocolMap();
        map.SetAddress("PSD", 0x29, verified: true, notes: "found by bus scan");
        map.SetValue("LH", "ram.inputSwitches", 0x0044, verified: false);
        map.SetFaultCode("LH", 0x11, 0x11, "MAF confirmed by unplugging", verified: true);
        map.Save(_path).Should().BeTrue();

        var loaded = ProtocolMap.Load(_path);

        loaded.GetAddress("PSD", 0x28).Should().Be(0x29);
        loaded.GetUShort("LH", "ram.inputSwitches", 0x0040).Should().Be(0x0044);
        loaded.GetFaultCodeDescriptions().Should()
            .ContainKey(("LH", (byte)0x11, (byte)0x11))
            .WhoseValue.Should().Be("MAF confirmed by unplugging");
        File.ReadAllText(_path).Should().Contain("verified").And.Contain("found by bus scan");
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyMapWithoutThrowing()
    {
        var map = ProtocolMap.Load(_path);

        map.GetAddress("LH", 0x11).Should().Be(0x11);
    }

    [Fact]
    public void Load_CorruptFile_ReturnsEmptyMapWithoutThrowing()
    {
        File.WriteAllText(_path, "{ not valid json !!!");

        var map = ProtocolMap.Load(_path);

        map.GetAddress("LH", 0x11).Should().Be(0x11);
    }

    [Fact]
    public void Get_RecordsAssumedDefault_SoTheSavedFileIsSelfDocumenting()
    {
        var map = new ProtocolMap();
        map.GetAddress("EZK", 0x12);
        map.GetByte("EZK", "ram.sensorData", 0x40);
        map.Save(_path);

        var text = File.ReadAllText(_path);

        text.Should().Contain("EZK").And.Contain("ram.sensorData").And.Contain("assumed");
    }

    [Fact]
    public void GetKeys_ListsRecordedKeysForModule()
    {
        var map = new ProtocolMap();
        map.GetByte("LH", "adc.mafVoltage", 0x02);
        map.SetValue("LH", "actuator.tankVentValve", 0x01, verified: false);

        map.GetKeys("LH").Should().Contain(["adc.mafVoltage", "actuator.tankVentValve"]);
    }

    [Fact]
    public void HexValues_ParseWithOrWithoutPrefix()
    {
        var map = new ProtocolMap();
        map.SetValue("LH", "a", 0x1F, verified: false);
        map.Save(_path);
        // A hand-edited file may drop the 0x prefix.
        File.WriteAllText(_path, File.ReadAllText(_path).Replace("0x1F", "1F"));

        ProtocolMap.Load(_path).GetByte("LH", "a", 0x00).Should().Be(0x1F);
    }

    [Fact]
    public void CorruptValueString_FallsBackWithoutThrowing()
    {
        var map = new ProtocolMap();
        map.SetValue("LH", "a", 0x10, verified: false);
        map.Save(_path);
        File.WriteAllText(_path, File.ReadAllText(_path).Replace("0x10", "banana"));

        ProtocolMap.Load(_path).GetByte("LH", "a", 0x55).Should().Be(0x55);
    }
}
