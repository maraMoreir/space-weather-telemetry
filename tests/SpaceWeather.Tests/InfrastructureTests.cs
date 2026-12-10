using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Ingestion;
using SpaceWeather.Infrastructure.Nasa;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Tests;

public class NormalizationAndWindowTests
{
    [Fact]
    public void Hash_is_independent_of_property_order_and_whitespace()
    {
        using var compact = JsonDocument.Parse("""{"b":1,"a":{"y":[1,2],"x":"s"}}""");
        using var reordered = JsonDocument.Parse("""{ "a": { "x": "s", "y": [1, 2] }, "b": 1 }""");
        Assert.Equal(PayloadNormalizer.Normalize(compact.RootElement).Hash, PayloadNormalizer.Normalize(reordered.RootElement).Hash);
    }

    [Fact]
    public void Hash_changes_when_content_changes()
    {
        using var original = JsonDocument.Parse("""{"speed":1350}""");
        using var revised = JsonDocument.Parse("""{"speed":1720}""");
        Assert.NotEqual(PayloadNormalizer.Normalize(original.RootElement).Hash, PayloadNormalizer.Normalize(revised.RootElement).Hash);
    }

    [Fact]
    public void Donki_window_first_run_uses_lookback_then_overlaps_last_end()
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var first = IngestionWindow.ForDonki(null, now, 14, 3, 30);
        Assert.Equal(new DateOnly(2026, 11, 25), first.Start);
        Assert.Equal(new DateOnly(2026, 12, 9), first.End);

        var next = IngestionWindow.ForDonki(now, now, 14, 3, 30);
        Assert.Equal(new DateOnly(2026, 12, 6), next.Start);

        var capped = IngestionWindow.ForDonki(now.AddDays(-90), now, 14, 3, 30);
        Assert.Equal(new DateOnly(2026, 11, 9), capped.Start);
    }

    [Fact]
    public void NeoWs_window_never_exceeds_seven_days()
    {
        var window = IngestionWindow.ForNeoWs(new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc), 2, 7);
        Assert.True(window.End.DayNumber - window.Start.DayNumber <= 7);
    }
}

public class NasaMappingTests
{
    [Fact]
    public void Maps_flare()
    {
        using var document = JsonDocument.Parse("""
          {"flrID":"2024-05-14T16:46:00-FLR-001","beginTime":"2024-05-14T16:46Z","peakTime":"2024-05-14T16:51Z","endTime":null,
           "classType":"X8.7","sourceLocation":"S18W89","activeRegionNum":13664,"linkedEvents":[{"activityID":"2024-05-14T17:36:00-CME-001"}]}
        """);
        var (id, data) = DonkiClient.MapFlare(document.RootElement)!.Value;
        Assert.Equal("2024-05-14T16:46:00-FLR-001", id);
        Assert.Equal("X8.7", data.FlareClass.ToString());
        Assert.Equal(new DateTime(2024, 5, 14, 16, 51, 0, DateTimeKind.Utc), data.PeakTimeUtc);
        Assert.Equal(13664, data.ActiveRegion);
        Assert.Single(data.LinkedEventIds);
    }

    [Fact]
    public void Maps_cme_using_most_accurate_analysis_and_enlil()
    {
        using var document = JsonDocument.Parse("""
          {"activityID":"CME-1","startTime":"2024-05-10T06:36Z","cmeAnalyses":[
             {"speed":500,"isMostAccurate":false,"enlilList":null},
             {"speed":1400,"halfAngle":50,"type":"O","isMostAccurate":true,"enlilList":[
                {"isEarthGB":true,"estimatedShockArrivalTime":"2024-05-11T12:00Z","kp_18":6,"kp_90":7.67,"kp_135":null,"kp_180":null}]}]}
        """);
        var (_, data) = DonkiClient.MapCme(document.RootElement)!.Value;
        Assert.Equal(1400, data.SpeedKmS);
        Assert.True(data.IsEarthDirected);
        Assert.Equal(7.67, data.PredictedKp!.Value.Value, 2);
        Assert.Equal(new DateTime(2024, 5, 11, 12, 0, 0, DateTimeKind.Utc), data.EstimatedShockArrivalUtc);
    }

    [Fact]
    public void Maps_storm_max_kp()
    {
        using var document = JsonDocument.Parse("""
          {"gstID":"GST-1","startTime":"2024-05-10T15:00Z","allKpIndex":[
            {"observedTime":"2024-05-10T15:00Z","kpIndex":8.33,"source":"NOAA"},{"observedTime":"2024-05-10T18:00Z","kpIndex":9,"source":"NOAA"}]}
        """);
        var (_, data) = DonkiClient.MapStorm(document.RootElement)!.Value;
        Assert.Equal(2, data.KpReadings.Count);
        Assert.Equal(9, GeomagneticStorm.Create(data, "h").MaxKp.Value);
    }

    [Fact]
    public void Maps_neo_feed_item()
    {
        using var document = JsonDocument.Parse("""
          {"id":"3542519","neo_reference_id":"3542519","name":"(2010 PK9)","is_potentially_hazardous_asteroid":true,"is_sentry_object":false,
           "estimated_diameter":{"meters":{"estimated_diameter_min":120.5,"estimated_diameter_max":269.4}},
           "close_approach_data":[{"epoch_date_close_approach":1733700000000,"relative_velocity":{"kilometers_per_second":"18.12"},
             "miss_distance":{"kilometers":"192200"},"orbiting_body":"Earth"}]}
        """);
        var data = NeoWsClient.Map(document.RootElement)!;
        Assert.Equal("3542519", data.NeoReferenceId);
        Assert.Equal(0.5, data.Approach.MissDistanceLunar, 3);
        Assert.Equal(18.12, data.Approach.RelativeVelocityKmS, 2);
        Assert.True(data.IsPotentiallyHazardous);
    }
}

public sealed class DonkiIngestionTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeDonki _donki = new();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewDb();
        await db.Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync() => _connection.DisposeAsync().AsTask();

    private SpaceWeatherDbContext NewDb() =>
        new(new DbContextOptionsBuilder<SpaceWeatherDbContext>().UseSqlite(_connection).Options);

    private async Task RunCycleAsync()
    {
        await using var db = NewDb();
        var meterFactory = new TestMeterFactory();
        var service = new DonkiIngestionService(db, _donki, new SpaceWeatherRiskEngine(RiskPolicy.Default), new SpaceWeatherTelemetry(meterFactory),
            Microsoft.Extensions.Options.Options.Create(new IngestionOptions()), TimeProvider.System, NullLogger<DonkiIngestionService>.Instance);
        await service.RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Repeated_cycles_are_idempotent_and_revisions_are_detected()
    {
        _donki.CmeSpeed = 1200;
        await RunCycleAsync();
        await RunCycleAsync();

        await using (var db = NewDb())
        {
            Assert.Equal(3, await db.SolarEvents.CountAsync());
            Assert.Equal(3, await db.RawSnapshots.CountAsync());
            var alertsAfterTwoRuns = await db.Alerts.CountAsync();
            Assert.True(alertsAfterTwoRuns > 0);
            Assert.Equal(alertsAfterTwoRuns, await db.OutboxMessages.CountAsync(message => message.Type == "AlertRaisedIntegrationEvent"));
            var condition = await db.Conditions.SingleAsync();
            Assert.Equal(RiskLevel.Critical, condition.Level);
        }

        _donki.CmeSpeed = 2300;
        await RunCycleAsync();

        await using (var db = NewDb())
        {
            var cme = await db.SolarEvents.OfType<CoronalMassEjection>().SingleAsync();
            Assert.Equal(2, cme.Revision);
            Assert.Equal(RiskLevel.Critical, cme.Risk);
            Assert.Equal(4, await db.RawSnapshots.CountAsync());
            Assert.Contains(await db.Alerts.Select(alert => alert.Title).ToListAsync(), title => title.StartsWith("CRÍTICO: evento CME"));
            Assert.All(await db.Checkpoints.ToListAsync(), checkpoint => Assert.Equal(0, checkpoint.ConsecutiveFailures));
        }
    }

    [Fact]
    public async Task Failure_in_one_endpoint_is_recorded_in_checkpoint_without_blocking_others()
    {
        _donki.FailStorms = true;
        await RunCycleAsync();
        await using var db = NewDb();
        var gst = await db.Checkpoints.SingleAsync(checkpoint => checkpoint.Source == "DONKI/GST");
        Assert.Equal(1, gst.ConsecutiveFailures);
        Assert.Equal(2, await db.SolarEvents.CountAsync());
    }

    private sealed class FakeDonki : IDonkiClient
    {
        public double CmeSpeed { get; set; } = 1200;
        public bool FailStorms { get; set; }
        private static readonly DateTime BaseTime = DateTime.UtcNow.AddHours(-10);

        private static NasaRecord<TData> Record<TData>(string id, TData data, string fingerprint) =>
            new(id, data, fingerprint, PayloadNormalizer.Hash(fingerprint));

        public Task<IReadOnlyList<NasaRecord<SolarFlareData>>> GetFlaresAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NasaRecord<SolarFlareData>>>(
                [Record("FLR-1", new SolarFlareData("FLR-1", BaseTime, BaseTime.AddMinutes(10), null, FlareClass.Parse("X2.3"), "S10W10", 1, null, []), "flr")]);

        public Task<IReadOnlyList<NasaRecord<CmeData>>> GetCmesAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NasaRecord<CmeData>>>(
                [Record("CME-1", new CmeData("CME-1", BaseTime.AddMinutes(30), CmeSpeed, 45, 0, 0, "O", true, DateTime.UtcNow.AddHours(15), new KpIndex(7), null, null, null, null, []), $"cme-{CmeSpeed}")]);

        public Task<IReadOnlyList<NasaRecord<GeomagneticStormData>>> GetStormsAsync(DateOnly start, DateOnly end, CancellationToken ct) =>
            FailStorms
                ? Task.FromException<IReadOnlyList<NasaRecord<GeomagneticStormData>>>(new HttpRequestException("429 Too Many Requests"))
                : Task.FromResult<IReadOnlyList<NasaRecord<GeomagneticStormData>>>(
                    [Record("GST-1", new GeomagneticStormData("GST-1", BaseTime.AddHours(5), [new KpReading(BaseTime.AddHours(5), 7.67, "NOAA")], null, []), "gst")]);
    }

    private sealed class TestMeterFactory : System.Diagnostics.Metrics.IMeterFactory
    {
        public System.Diagnostics.Metrics.Meter Create(System.Diagnostics.Metrics.MeterOptions options) => new(options);
        public void Dispose() { }
    }
}
