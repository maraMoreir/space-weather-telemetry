using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Infrastructure.Nasa;

public sealed class NeoWsClient(HttpClient http, ILogger<NeoWsClient> logger) : INeoWsClient
{
    public const int MaxFeedDays = 7;

    public async Task<IReadOnlyList<NasaRecord<NearEarthObjectData>>> GetFeedAsync(DateOnly start, DateOnly end, CancellationToken ct)
    {
        if (end.DayNumber - start.DayNumber > MaxFeedDays)
            throw new ArgumentOutOfRangeException(nameof(end), "NeoWs feed supports at most 7 days per request.");

        using var response = await http.GetAsync($"neo/rest/v1/feed?start_date={start:yyyy-MM-dd}&end_date={end:yyyy-MM-dd}", ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var recordsById = new Dictionary<string, NasaRecord<NearEarthObjectData>>();
        if (document.RootElement["near_earth_objects"] is not { ValueKind: JsonValueKind.Object } days) return [];

        foreach (var day in days.EnumerateObject())
        foreach (var neo in day.Value.EnumerateArray())
        {
            try
            {
                if (Map(neo) is not { } data) continue;
                if (recordsById.TryGetValue(data.NeoReferenceId, out var existing) &&
                    existing.Data.Approach.MissDistanceKm <= data.Approach.MissDistanceKm) continue;
                var (json, hash) = PayloadNormalizer.Normalize(neo);
                recordsById[data.NeoReferenceId] = new(data.NeoReferenceId, data, json, hash);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                logger.LogWarning(ex, "Skipping malformed NeoWs record");
            }
        }
        return [.. recordsById.Values];
    }

    public async Task<NeoLookupResult?> LookupAsync(string neoReferenceId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"neo/rest/v1/neo/{Uri.EscapeDataString(neoReferenceId)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var orbitClass = document.RootElement["orbital_data"]?["orbit_class"];
        var label = orbitClass is { } orbit
            ? $"{orbit.GetStringOrNull("orbit_class_type")} — {orbit.GetStringOrNull("orbit_class_description")}".Trim(' ', '—')
            : null;
        return new NeoLookupResult(neoReferenceId, label);
    }

    internal static NearEarthObjectData? Map(JsonElement neo)
    {
        var neoReferenceId = neo.GetStringOrNull("neo_reference_id") ?? neo.GetStringOrNull("id");
        if (neoReferenceId is null) return null;

        var closestEarthApproach = neo.EnumerateArrayOrEmpty("close_approach_data")
            .Where(approach => string.Equals(approach.GetStringOrNull("orbiting_body"), "Earth", StringComparison.OrdinalIgnoreCase))
            .Select(approach => new
            {
                TimeUtc = approach.GetNumberOrNull("epoch_date_close_approach") is { } epochMilliseconds
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)epochMilliseconds).UtcDateTime
                    : JsonRead.ParseUtc(approach.GetStringOrNull("close_approach_date")),
                MissDistanceKm = approach["miss_distance"]?.GetNumberOrNull("kilometers"),
                VelocityKmS = approach["relative_velocity"]?.GetNumberOrNull("kilometers_per_second"),
            })
            .Where(approach => approach.TimeUtc is not null && approach.MissDistanceKm is not null && approach.VelocityKmS is not null)
            .OrderBy(approach => approach.MissDistanceKm)
            .FirstOrDefault();
        if (closestEarthApproach is null) return null;

        var isPotentiallyHazardous = neo.IsTrue("is_potentially_hazardous_asteroid");
        var diameterMeters = neo["estimated_diameter"]?["meters"];

        return new NearEarthObjectData(
            neoReferenceId,
            (neo.GetStringOrNull("name") ?? neoReferenceId).Trim(),
            neo.GetStringOrNull("nasa_jpl_url"),
            neo.GetNumberOrNull("absolute_magnitude_h"),
            diameterMeters?.GetNumberOrNull("estimated_diameter_min"),
            diameterMeters?.GetNumberOrNull("estimated_diameter_max"),
            isPotentiallyHazardous,
            neo.IsTrue("is_sentry_object"),
            new OrbitalApproach(
                closestEarthApproach.TimeUtc!.Value,
                closestEarthApproach.MissDistanceKm!.Value,
                closestEarthApproach.VelocityKmS!.Value,
                isPotentiallyHazardous));
    }
}
