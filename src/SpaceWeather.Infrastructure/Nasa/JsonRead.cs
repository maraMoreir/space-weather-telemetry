using System.Globalization;
using System.Text.Json;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>
/// Leitura tolerante do JSON da NASA: campos ausentes, nulos ou com tipo inesperado viram <c>null</c> em vez de exceção.
/// </summary>
internal static class JsonRead
{
    extension(JsonElement element)
    {
        public JsonElement? this[string name] =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Null
                ? property
                : null;

        public string? GetStringOrNull(string name) => element[name] is { } property
            ? property.ValueKind == JsonValueKind.String ? property.GetString() : property.GetRawText()
            : null;

        public double? GetNumberOrNull(string name) => element[name] is { } property ? property.ValueKind switch
        {
            JsonValueKind.Number => property.GetDouble(),
            JsonValueKind.String when double.TryParse(property.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        } : null;

        public bool IsTrue(string name) => element[name] is { ValueKind: JsonValueKind.True };

        public DateTime? GetUtcDateTimeOrNull(string name) => ParseUtc(element.GetStringOrNull(name));

        public IEnumerable<JsonElement> EnumerateArrayOrEmpty(string name) =>
            element[name] is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

        public IReadOnlyList<string> GetLinkedActivityIds() =>
            [.. element.EnumerateArrayOrEmpty("linkedEvents").Select(linked => linked.GetStringOrNull("activityID")).OfType<string>()];
    }

    public static DateTime? ParseUtc(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;
}
