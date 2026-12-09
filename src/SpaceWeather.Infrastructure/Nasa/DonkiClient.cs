using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>DONKI (Space Weather Database Of Notifications, Knowledge, Information) client + anti-corruption mapping.</summary>
public sealed class DonkiClient(HttpClient http, ILogger<DonkiClient> logger) : IDonkiClient
{
    public Task<IReadOnlyList<NasaRecord<SolarFlareData>>> GetFlaresAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
        FetchAsync("FLR", start, end, MapFlare, ct);

    public Task<IReadOnlyList<NasaRecord<CmeData>>> GetCmesAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
        FetchAsync("CME", start, end, MapCme, ct);

    public Task<IReadOnlyList<NasaRecord<GeomagneticStormData>>> GetStormsAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
        FetchAsync("GST", start, end, MapStorm, ct);

    private async Task<IReadOnlyList<NasaRecord<T>>> FetchAsync<T>(
        string endpoint, DateOnly start, DateOnly end, Func<JsonElement, (string Id, T Data)?> map, CancellationToken ct)
    {
        var url = $"DONKI/{endpoint}?startDate={start:yyyy-MM-dd}&endDate={end:yyyy-MM-dd}";
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();

        // DONKI returns an empty body (not "[]") when there is nothing in the window.
        var body = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(body)) return [];

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        List<NasaRecord<T>> result = [with(capacity: doc.RootElement.GetArrayLength())];
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            try
            {
                if (map(item) is not { } mapped) continue;
                var (json, hash) = PayloadNormalizer.Normalize(item);
                result.Add(new NasaRecord<T>(mapped.Id, mapped.Data, json, hash));
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                logger.LogWarning(ex, "Skipping malformed DONKI {Endpoint} record", endpoint);
            }
        }
        return result;
    }

    internal static (string, SolarFlareData)? MapFlare(JsonElement e)
    {
        if (e.Str("flrID") is not { } id || e.Time("beginTime") is not { } begin) return null;
        if (!FlareClass.TryParse(e.Str("classType"), out var fc)) return null;
        return (id, new SolarFlareData(
            id, begin, e.Time("peakTime"), e.Time("endTime"), fc,
            e.Str("sourceLocation"), (int?)e.Num("activeRegionNum"), e.Str("link"), e.LinkedIds()));
    }

    internal static (string, CmeData)? MapCme(JsonElement e)
    {
        if (e.Str("activityID") is not { } id || e.Time("startTime") is not { } start) return null;

        var analyses = e.Arr("cmeAnalyses").ToList();
        var best = analyses.FirstOrDefault(a => a.Bool("isMostAccurate"));
        if (best.ValueKind == JsonValueKind.Undefined) best = analyses.LastOrDefault();

        double? speed = null, halfAngle = null, lat = null, lon = null;
        string? type = null;
        var earthDirected = false;
        DateTime? eta = null;
        double? predictedKp = null;

        if (best.ValueKind == JsonValueKind.Object)
        {
            speed = best.Num("speed");
            halfAngle = best.Num("halfAngle");
            lat = best.Num("latitude");
            lon = best.Num("longitude");
            type = best.Str("type");

            foreach (var enlil in best.Arr("enlilList"))
            {
                var arrival = enlil.Time("estimatedShockArrivalTime");
                if (enlil.Bool("isEarthGB") || arrival is not null)
                {
                    earthDirected = true;
                    if (arrival is { } a && (eta is null || a < eta)) eta = a;
                }
                foreach (var k in new[] { "kp_18", "kp_90", "kp_135", "kp_180" })
                    if (enlil.Num(k) is { } kp && kp > (predictedKp ?? 0)) predictedKp = kp;
            }
        }

        return (id, new CmeData(
            id, start, speed, halfAngle, lat, lon, type, earthDirected, eta,
            predictedKp is { } p ? new KpIndex(Math.Clamp(p, 0, 9)) : null,
            e.Str("note"), e.Str("sourceLocation"), (int?)e.Num("activeRegionNum"), e.Str("link"), e.LinkedIds()));
    }

    internal static (string, GeomagneticStormData)? MapStorm(JsonElement e)
    {
        if (e.Str("gstID") is not { } id || e.Time("startTime") is not { } start) return null;
        var readings = e.Arr("allKpIndex")
            .Select(k => (Time: k.Time("observedTime"), Kp: k.Num("kpIndex"), Source: k.Str("source")))
            .Where(k => k.Time is not null && k.Kp is not null)
            .Select(k => new KpReading(k.Time!.Value, k.Kp!.Value, k.Source))
            .ToList();
        return (id, new GeomagneticStormData(id, start, readings, e.Str("link"), e.LinkedIds()));
    }
}
