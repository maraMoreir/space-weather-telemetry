using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>
/// Ordena as chaves do JSON e calcula o SHA-256, para detectar se a NASA revisou um registro já ingerido.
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
        JsonObject jsonObject => new JsonObject(jsonObject
            .OrderBy(property => property.Key, StringComparer.Ordinal)
            .Select(property => KeyValuePair.Create(property.Key, Canonicalize(property.Value?.DeepClone())))),
        JsonArray jsonArray => new JsonArray([.. jsonArray.Select(item => Canonicalize(item?.DeepClone()))]),
        _ => node?.DeepClone(),
    };
}
