using CommunityToolkit.Mvvm.ComponentModel;

namespace Porsche928Diagnostics.ViewModels;

/// <summary>
/// One live cell in the channel explorer grid (an ADC channel or a RAM
/// byte). Changed highlights the cell after its value moved between sweeps —
/// the operator changes something physical (blips the throttle, opens a
/// door) and watches which cell reacts.
/// </summary>
public partial class ChannelCellViewModel : ObservableObject
{
    public int Index { get; }
    public string Label { get; }

    [ObservableProperty] private string _valueText = "—";
    [ObservableProperty] private bool _changed;
    [ObservableProperty] private bool _supported = true;

    private byte? _lastValue;

    public ChannelCellViewModel(int index, string label)
    {
        Index = index;
        Label = label;
    }

    public void Update(byte value)
    {
        Changed = _lastValue.HasValue && _lastValue.Value != value;
        _lastValue = value;
        Supported = true;
        ValueText = $"0x{value:X2} ({value})";
    }

    public void MarkUnsupported()
    {
        Supported = false;
        Changed = false;
        ValueText = "NACK";
    }
}
