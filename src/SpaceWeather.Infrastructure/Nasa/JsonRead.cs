using System.Globalization;
using System.Text.Json;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>Lenient readers for NASA payloads (fields are often null, missing or numeric strings).</summary>
internal static class JsonRead
{
    extension(JsonElement e)
    {
        /// <summary>C# 15 extension indexer: <c>element["name"]</c> → the property, or null when missing/null.</summary>
        public JsonElement? this[string name] =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

        public string? Str(string name) => e[name] is { } v
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()
            : null;

        public double? Num(string name) => e[name] is { } v ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        } : null;

        public bool Bool(string name) => e[name] is { ValueKind: JsonValueKind.True };

        public DateTime? Time(string name) => ParseTime(e.Str(name));

        public IEnumerable<JsonElement> Arr(string name) =>
            e[name] is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];

        public IReadOnlyList<string> LinkedIds() =>
            [.. e.Arr("linkedEvents").Select(l => l.Str("activityID")).OfType<string>()];
    }

    public static DateTime? ParseTime(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
            : null;
}
