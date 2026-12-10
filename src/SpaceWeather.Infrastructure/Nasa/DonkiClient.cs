using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Infrastructure.Nasa;

public sealed class DonkiClient(HttpClient http, ILogger<DonkiClient> logger) : IDonkiClient
{
    private static readonly string[] KpForecastFields = ["kp_18", "kp_90", "kp_135", "kp_180"];

    public Task<IReadOnlyList<NasaRecord<SolarFlareData>>> GetFlaresAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
        FetchAsync("FLR", start, end, MapFlare, ct);

    public Task<IReadOnlyList<NasaRecord<CmeData>>> GetCmesAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
        FetchAsync("CME", start, end, MapCme, ct);

    public Task<IReadOnlyList<NasaRecord<GeomagneticStormData>>> GetStormsAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
        FetchAsync("GST", start, end, MapStorm, ct);

    private async Task<IReadOnlyList<NasaRecord<T>>> FetchAsync<T>(
        string endpoint, DateOnly start, DateOnly end, Func<JsonElement, (string ExternalId, T Data)?> map, CancellationToken ct)
    {
        var url = $"DONKI/{endpoint}?startDate={start:yyyy-MM-dd}&endDate={end:yyyy-MM-dd}";
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(body)) return [];

        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

        List<NasaRecord<T>> result = [with(capacity: document.RootElement.GetArrayLength())];
        foreach (var item in document.RootElement.EnumerateArray())
        {
            try
            {
                if (map(item) is not { } mapped) continue;
                var (json, hash) = PayloadNormalizer.Normalize(item);
                result.Add(new NasaRecord<T>(mapped.ExternalId, mapped.Data, json, hash));
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
            {
                logger.LogWarning(ex, "Skipping malformed DONKI {Endpoint} record", endpoint);
            }
        }
        return result;
    }

    internal static (string ExternalId, SolarFlareData Data)? MapFlare(JsonElement flare)
    {
        if (flare.GetStringOrNull("flrID") is not { } flareId || flare.GetUtcDateTimeOrNull("beginTime") is not { } beginTime) return null;
        if (!FlareClass.TryParse(flare.GetStringOrNull("classType"), out var flareClass)) return null;
        return (flareId, new SolarFlareData(
            flareId, beginTime, flare.GetUtcDateTimeOrNull("peakTime"), flare.GetUtcDateTimeOrNull("endTime"), flareClass,
            flare.GetStringOrNull("sourceLocation"), (int?)flare.GetNumberOrNull("activeRegionNum"), flare.GetStringOrNull("link"),
            flare.GetLinkedActivityIds()));
    }

    internal static (string ExternalId, CmeData Data)? MapCme(JsonElement cme)
    {
        if (cme.GetStringOrNull("activityID") is not { } activityId || cme.GetUtcDateTimeOrNull("startTime") is not { } startTime) return null;

        var analyses = cme.EnumerateArrayOrEmpty("cmeAnalyses").ToList();
        var primaryAnalysis = analyses.FirstOrDefault(analysis => analysis.IsTrue("isMostAccurate"));
        if (primaryAnalysis.ValueKind == JsonValueKind.Undefined) primaryAnalysis = analyses.LastOrDefault();

        double? speed = null, halfAngle = null, latitude = null, longitude = null;
        string? analysisType = null;
        var isEarthDirected = false;
        DateTime? earliestShockArrival = null;
        double? highestPredictedKp = null;

        if (primaryAnalysis.ValueKind == JsonValueKind.Object)
        {
            speed = primaryAnalysis.GetNumberOrNull("speed");
            halfAngle = primaryAnalysis.GetNumberOrNull("halfAngle");
            latitude = primaryAnalysis.GetNumberOrNull("latitude");
            longitude = primaryAnalysis.GetNumberOrNull("longitude");
            analysisType = primaryAnalysis.GetStringOrNull("type");

            foreach (var enlilModel in primaryAnalysis.EnumerateArrayOrEmpty("enlilList"))
            {
                var shockArrival = enlilModel.GetUtcDateTimeOrNull("estimatedShockArrivalTime");
                if (enlilModel.IsTrue("isEarthGB") || shockArrival is not null)
                {
                    isEarthDirected = true;
                    if (shockArrival is { } arrival && (earliestShockArrival is null || arrival < earliestShockArrival))
                        earliestShockArrival = arrival;
                }
                foreach (var kpField in KpForecastFields)
                {
                    if (enlilModel.GetNumberOrNull(kpField) is { } kp && kp > (highestPredictedKp ?? 0))
                        highestPredictedKp = kp;
                }
            }
        }

        return (activityId, new CmeData(
            activityId, startTime, speed, halfAngle, latitude, longitude, analysisType, isEarthDirected, earliestShockArrival,
            highestPredictedKp is { } predictedKp ? new KpIndex(Math.Clamp(predictedKp, 0, 9)) : null,
            cme.GetStringOrNull("note"), cme.GetStringOrNull("sourceLocation"), (int?)cme.GetNumberOrNull("activeRegionNum"),
            cme.GetStringOrNull("link"), cme.GetLinkedActivityIds()));
    }

    internal static (string ExternalId, GeomagneticStormData Data)? MapStorm(JsonElement storm)
    {
        if (storm.GetStringOrNull("gstID") is not { } stormId || storm.GetUtcDateTimeOrNull("startTime") is not { } startTime) return null;
        var readings = storm.EnumerateArrayOrEmpty("allKpIndex")
            .Select(kpEntry => (
                ObservedAt: kpEntry.GetUtcDateTimeOrNull("observedTime"),
                Kp: kpEntry.GetNumberOrNull("kpIndex"),
                Source: kpEntry.GetStringOrNull("source")))
            .Where(reading => reading.ObservedAt is not null && reading.Kp is not null)
            .Select(reading => new KpReading(reading.ObservedAt!.Value, reading.Kp!.Value, reading.Source))
            .ToList();
        return (stormId, new GeomagneticStormData(stormId, startTime, readings, storm.GetStringOrNull("link"), storm.GetLinkedActivityIds()));
    }
}
