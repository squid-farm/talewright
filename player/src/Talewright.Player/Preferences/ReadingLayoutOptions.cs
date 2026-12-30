using System.Text.Json;

namespace Talewright.Player.Preferences;

internal static class ReadingLayoutOptions
{
    private static readonly JsonElement Definitions = ReadDefinitions();

    internal static ReadingLayoutOption<PlayerReadingWidth> Width { get; } = new(Definitions.GetProperty("readingWidth"));
    internal static ReadingLayoutOption<PlayerLineSpacing> Spacing { get; } = new(Definitions.GetProperty("lineSpacing"));

    private static JsonElement ReadDefinitions()
    {
        const string startMarker = "/* reading-layout:start */";
        const string endMarker = "/* reading-layout:end */";
        using var reader = new StreamReader(typeof(ReadingLayoutOptions).Assembly.GetManifestResourceStream("PlayerPreferencesBootstrap.js")
            ?? throw new InvalidOperationException("The shared reading layout definitions were not embedded."));
        var script = reader.ReadToEnd();
        var start = script.IndexOf(startMarker, StringComparison.Ordinal);
        var end = script.IndexOf(endMarker, StringComparison.Ordinal);
        if (start < 0 || end < start + startMarker.Length)
        {
            throw new InvalidOperationException("The shared reading layout definitions are missing.");
        }

        using var definitions = JsonDocument.Parse(script.AsMemory(start + startMarker.Length, end - start - startMarker.Length));
        return definitions.RootElement.Clone();
    }
}

internal sealed class ReadingLayoutOption<T> where T : struct, Enum
{
    private readonly Dictionary<T, string> _wireValues;

    internal ReadingLayoutOption(JsonElement definition)
    {
        var options = definition.GetProperty("values").EnumerateArray()
            .Select(static value => value.GetString() ?? throw new InvalidOperationException("Reading layout values cannot be null."))
            .Select(static wire => (Value: Enum.Parse<T>(wire, ignoreCase: true), Wire: wire))
            .ToArray();
        _wireValues = options.ToDictionary(static option => option.Value, static option => option.Wire);
        Values = Array.AsReadOnly(options.Select(static option => option.Value).ToArray());
        Default = ParseSelection(definition.GetProperty("fallback").GetString());
    }

    internal IReadOnlyList<T> Values { get; }
    internal T Default { get; }

    internal string ToWire(T value) => _wireValues.TryGetValue(value, out var wire)
        ? wire
        : throw new ArgumentOutOfRangeException(nameof(value), value, $"Unknown player {typeof(T).Name} value.");

    internal bool TryParse(string? wire, out T value)
    {
        foreach (var pair in _wireValues)
        {
            if (pair.Value == wire)
            {
                value = pair.Key;
                return true;
            }
        }

        value = Default;
        return false;
    }

    internal T ParseSelection(string? wire) => TryParse(wire, out var value)
        ? value
        : throw new InvalidOperationException($"Unknown player {typeof(T).Name} selection '{wire}'.");
}
