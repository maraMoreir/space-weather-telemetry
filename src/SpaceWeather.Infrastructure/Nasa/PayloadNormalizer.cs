using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>
/// Canonical JSON (recursively sorted keys, compact) + SHA-256, so the same logical payload always yields the same hash
/// regardless of property order or whitespace. Used for idempotent de-duplication.
/// </summary>
public static class PayloadNormalizer
{
    public static (string NormalizedJson, string Hash) Normalize(JsonElement element)
    {
        var node = Canonicalize(JsonNode.Parse(element.GetRawText()));
        var json = node?.ToJsonString() ?? "null";
        return (json, Hash(json));
    }

    public static string Hash(string normalizedJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedJson)));

    private static JsonNode? Canonicalize(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Canonicalize(p.Value?.DeepClone())))),
        JsonArray arr => new JsonArray([.. arr.Select(i => Canonicalize(i?.DeepClone()))]),
        _ => node?.DeepClone(),
    };
}
