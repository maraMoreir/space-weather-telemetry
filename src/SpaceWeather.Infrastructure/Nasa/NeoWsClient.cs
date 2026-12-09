using System.Text.Json;
using Microsoft.Extensions.Logging;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>NeoWs (Near Earth Object Web Service): feed + lookup.</summary>
public sealed class NeoWsClient(HttpClient http, ILogger<NeoWsClient> logger) : INeoWsClient
{
    public async Task<IReadOnlyList<NasaRecord<NearEarthObjectData>>> GetFeedAsync(DateOnly start, DateOnly end, CancellationToken ct)
    {
        if (end.DayNumber - start.DayNumber > 7)
            throw new ArgumentOutOfRangeException(nameof(end), "NeoWs feed supports at most 7 days per request.");

        using var response = await http.GetAsync($"neo/rest/v1/feed?start_date={start:yyyy-MM-dd}&end_date={end:yyyy-MM-dd}", ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var byId = new Dictionary<string, NasaRecord<NearEarthObjectData>>();
        if (doc.RootElement.Prop("near_earth_objects") is not { ValueKind: JsonValueKind.Object } days) return [];

        foreach (var day in days.EnumerateObject())
        foreach (var neo in day.Value.EnumerateArray())
        {
            try
            {
                if (Map(neo) is not { } data) continue;
                // Keep the closest approach if the same object shows up on several days.
                if (byId.TryGetValue(data.NeoReferenceId, out var existing) &&
                    existing.Data.Approach.MissDistanceKm <= data.Approach.MissDistanceKm) continue;
                var (json, hash) = PayloadNormalizer.Normalize(neo);
                byId[data.NeoReferenceId] = new(data.NeoReferenceId, data, json, hash);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                logger.LogWarning(ex, "Skipping malformed NeoWs record");
            }
        }
        return [.. byId.Values];
    }

    public async Task<NeoLookupResult?> LookupAsync(string neoReferenceId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"neo/rest/v1/neo/{Uri.EscapeDataString(neoReferenceId)}", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var orbitClass = doc.RootElement.Prop("orbital_data")?.Prop("orbit_class");
        var label = orbitClass is { } oc
            ? $"{oc.Str("orbit_class_type")} — {oc.Str("orbit_class_description")}".Trim(' ', '—')
            : null;
        return new NeoLookupResult(neoReferenceId, label);
    }

    internal static NearEarthObjectData? Map(JsonElement neo)
    {
        var id = neo.Str("neo_reference_id") ?? neo.Str("id");
        if (id is null) return null;

        var approach = neo.Arr("close_approach_data")
            .Where(a => string.Equals(a.Str("orbiting_body"), "Earth", StringComparison.OrdinalIgnoreCase))
            .Select(a => new
            {
                Time = a.Num("epoch_date_close_approach") is { } ms
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).UtcDateTime
                    : JsonRead.ParseTime(a.Str("close_approach_date")),
                Km = a.Prop("miss_distance")?.Num("kilometers"),
                Vel = a.Prop("relative_velocity")?.Num("kilometers_per_second"),
            })
            .Where(a => a.Time is not null && a.Km is not null && a.Vel is not null)
            .OrderBy(a => a.Km)
            .FirstOrDefault();
        if (approach is null) return null;

        var pha = neo.Bool("is_potentially_hazardous_asteroid");
        var meters = neo.Prop("estimated_diameter")?.Prop("meters");

        return new NearEarthObjectData(
            id,
            (neo.Str("name") ?? id).Trim(),
            neo.Str("nasa_jpl_url"),
            neo.Num("absolute_magnitude_h"),
            meters?.Num("estimated_diameter_min"),
            meters?.Num("estimated_diameter_max"),
            pha,
            neo.Bool("is_sentry_object"),
            new OrbitalApproach(approach.Time!.Value, approach.Km!.Value, approach.Vel!.Value, pha));
    }
}
