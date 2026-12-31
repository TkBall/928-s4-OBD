using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Porsche928Diagnostics.Protocol;

/// <summary>
/// The editable protocol map: every 928-specific number this application
/// assumes (ECU addresses, ADC channels, RAM addresses, actuator channels,
/// fault-code meanings) can be overridden by `protocol-map.json` next to the
/// exe, so corrections discovered on the car never require a rebuild.
///
/// Reads record their compiled fallback into the map as "assumed", which
/// makes the saved file a complete, self-documenting list of everything the
/// app currently believes. Discovery features write entries back as
/// "verified" with a date. Values are hex strings ("0x11"); a missing or
/// corrupt file or entry silently falls back to the compiled default.
/// </summary>
public sealed class ProtocolMap
{
    public sealed class Entry
    {
        public string Value { get; set; } = "0x00";
        public string Status { get; set; } = "assumed"; // "assumed" | "verified"
        public string? VerifiedOn { get; set; }         // ISO date set when verified on the car
        public string? Notes { get; set; }
    }

    public sealed class ModuleEntries
    {
        public Entry? Address { get; set; }
        public Dictionary<string, Entry> Values { get; set; } = new();
        public Dictionary<string, Entry> FaultCodes { get; set; } = new();
    }

    private sealed class MapDocument
    {
        public int Version { get; set; } = 1;
        public string Comment { get; set; } =
            "Porsche 928 protocol map. 'assumed' values are unverified guesses; " +
            "'verified' values were confirmed against a real car. Hex values. " +
            "Edit freely — corrupt entries fall back to compiled defaults.";
        public Dictionary<string, ModuleEntries> Modules { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _lock = new();
    private readonly MapDocument _doc;

    public ProtocolMap() : this(new MapDocument()) { }

    private ProtocolMap(MapDocument doc) => _doc = doc;

    // ---- Reads (record their fallback as an assumption) ---------------------

    public byte GetAddress(string module, byte fallback)
    {
        lock (_lock)
        {
            var m = GetModule(module);
            m.Address ??= new Entry { Value = Hex(fallback) };
            return ParseByte(m.Address.Value) ?? fallback;
        }
    }

    public byte GetByte(string module, string key, byte fallback)
        => (byte)GetValue(module, key, fallback, Hex(fallback), 0xFF);

    public ushort GetUShort(string module, string key, ushort fallback)
        => (ushort)GetValue(module, key, fallback, Hex(fallback), 0xFFFF);

    private int GetValue(string module, string key, int fallback, string fallbackText, int max)
    {
        lock (_lock)
        {
            var values = GetModule(module).Values;
            if (!values.TryGetValue(key, out var entry))
            {
                values[key] = new Entry { Value = fallbackText };
                return fallback;
            }
            int? parsed = ParseInt(entry.Value);
            return parsed is int v && v >= 0 && v <= max ? v : fallback;
        }
    }

    public IReadOnlyList<string> GetKeys(string module)
    {
        lock (_lock)
            return GetModule(module).Values.Keys.OrderBy(k => k).ToList();
    }

    /// <summary>Learned fault codes: (module, byte1, byte2) → description.</summary>
    public IReadOnlyDictionary<(string, byte, byte), string> GetFaultCodeDescriptions()
    {
        lock (_lock)
        {
            var result = new Dictionary<(string, byte, byte), string>();
            foreach (var (module, entries) in _doc.Modules)
            foreach (var (key, entry) in entries.FaultCodes)
            {
                // Key is the hex byte pair ("1111"); Value holds the description.
                if (key.Length == 4
                    && byte.TryParse(key[..2], System.Globalization.NumberStyles.HexNumber, null, out byte b1)
                    && byte.TryParse(key[2..], System.Globalization.NumberStyles.HexNumber, null, out byte b2))
                {
                    result[(module, b1, b2)] = entry.Value;
                }
            }
            return result;
        }
    }

    // ---- Writes (discovery results) -----------------------------------------

    public void SetAddress(string module, byte value, bool verified, string? notes = null)
    {
        lock (_lock)
            GetModule(module).Address = NewEntry(Hex(value), verified, notes);
    }

    public void SetValue(string module, string key, int value, bool verified, string? notes = null)
    {
        lock (_lock)
            GetModule(module).Values[key] = NewEntry(
                value <= 0xFF ? Hex((byte)value) : Hex((ushort)value), verified, notes);
    }

    public void SetFaultCode(string module, byte b1, byte b2, string description, bool verified, string? notes = null)
    {
        lock (_lock)
            GetModule(module).FaultCodes[$"{b1:X2}{b2:X2}"] = NewEntry(description, verified, notes);
    }

    // ---- Persistence ---------------------------------------------------------

    /// <summary>Loads the map; a missing or corrupt file yields an empty map.</summary>
    public static ProtocolMap Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new ProtocolMap();
            var doc = JsonSerializer.Deserialize<MapDocument>(File.ReadAllText(path), JsonOptions);
            return doc is null ? new ProtocolMap() : new ProtocolMap(doc);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ProtocolMap();
        }
    }

    /// <summary>Best-effort save; returns false when the location is unwritable.</summary>
    public bool Save(string path)
    {
        try
        {
            lock (_lock)
                File.WriteAllText(path, JsonSerializer.Serialize(_doc, JsonOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---- Helpers -------------------------------------------------------------

    private ModuleEntries GetModule(string module)
    {
        if (!_doc.Modules.TryGetValue(module, out var m))
            _doc.Modules[module] = m = new ModuleEntries();
        return m;
    }

    private static Entry NewEntry(string value, bool verified, string? notes) => new()
    {
        Value = value,
        Status = verified ? "verified" : "assumed",
        VerifiedOn = verified ? DateTime.Now.ToString("yyyy-MM-dd") : null,
        Notes = notes,
    };

    private static string Hex(byte value) => $"0x{value:X2}";
    private static string Hex(ushort value) => $"0x{value:X4}";

    private static byte? ParseByte(string text)
        => ParseInt(text) is int v and >= 0 and <= 0xFF ? (byte)v : null;

    private static int? ParseInt(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        return int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out int v) ? v : null;
    }
}
