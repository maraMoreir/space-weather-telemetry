using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Nasa;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Infrastructure.Ingestion;

public sealed class NeoWsIngestionService(
    SpaceWeatherDbContext db,
    INeoWsClient neoWs,
    SpaceWeatherRiskEngine engine,
    SpaceWeatherTelemetry telemetry,
    IOptions<IngestionOptions> options,
    TimeProvider clock,
    ILogger<NeoWsIngestionService> logger)
{
    private const string Source = "NeoWs/feed";
    private const int MaxNeosPerUpdate = 100;

    private readonly NeoWsIngestionOptions _options = options.Value.NeoWs;

    public async Task RunAsync(CancellationToken ct)
    {
        using var activity = SpaceWeatherTelemetry.ActivitySource.StartActivity("neows.ingest");
        var checkpoint = await db.Checkpoints.FindAsync([Source], ct);
        if (checkpoint is null)
        {
            checkpoint = new IngestionCheckpoint { Source = Source };
            db.Checkpoints.Add(checkpoint);
        }

        var window = IngestionWindow.ForNeoWs(clock.GetUtcNow().UtcDateTime, _options.OverlapDays, _options.LookAheadDays);
        var stats = new IngestionStats();
        var changed = new List<NearEarthObject>();
        var stopwatch = Stopwatch.StartNew();
        var outcome = "success";

        try
        {
            var records = await neoWs.GetFeedAsync(window.Start, window.End, ct);
            var ids = records.Select(record => record.ExternalId).ToList();
            var existing = await db.NearEarthObjects
                .Where(neo => ids.Contains(neo.ExternalId))
                .ToDictionaryAsync(neo => neo.ExternalId, ct);

            foreach (var record in records)
            {
                UpsertOutcome result;
                if (!existing.TryGetValue(record.ExternalId, out var neo))
                {
                    neo = NearEarthObject.Create(record.Data, record.PayloadHash);
                    db.NearEarthObjects.Add(neo);
                    result = new Created(record.ExternalId);
                }
                else if (neo.HasSamePayload(record.PayloadHash))
                {
                    stats.Track(new Unchanged(record.ExternalId));
                    telemetry.IngestedRecords.Add(1, new("source", Source), new("outcome", "unchanged"));
                    continue;
                }
                else
                {
                    neo.Revise(record.Data, record.PayloadHash);
                    result = new Revised(record.ExternalId, neo.Revision);
                }

                await AddSnapshotAsync(record, ct);

                neo.ApplyAssessment(engine.Assess(neo));
                changed.Add(neo);
                stats.Track(result);
                telemetry.IngestedRecords.Add(1, new("source", Source), new("outcome", result is Created ? "created" : "revised"));
            }

            await EnrichAsync(changed, ct);
            checkpoint.MarkSuccess(window.Start, window.End, records.Count);

            if (stats.HasChanges)
            {
                var condition = await db.Conditions.FindAsync([SpaceWeatherCondition.GlobalId], ct);
                db.AddToOutbox(new TelemetryUpdatedIntegrationEvent(
                    "NeoWs",
                    condition?.ToDto() ?? new ConditionDto(RiskLevel.Low.Name, ["Aguardando o primeiro ciclo do DONKI"], DateTime.UtcNow),
                    [],
                    [.. changed.OrderBy(neo => neo.Approach.MissDistanceKm).Take(MaxNeosPerUpdate).Select(neo => neo.ToDto())],
                    stats.CreatedCount, stats.RevisedCount, await db.GetCheckpointSnapshotAsync(ct)));
            }
        }
        catch (Exception ex) when (ex is NasaBudgetExceededException or HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
        {
            outcome = "skipped";
            checkpoint.MarkSkipped($"Skipped: {ex.Message}");
            logger.LogWarning("{Source} cycle skipped: {Reason}", Source, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            outcome = "failure";
            checkpoint.MarkFailure($"{ex.GetType().Name}: {ex.Message}");
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "NeoWs ingestion failed for window {Start}..{End}", window.Start, window.End);
        }
        finally
        {
            telemetry.IngestDuration.Record(stopwatch.Elapsed.TotalMilliseconds, new("source", Source), new("outcome", outcome));
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("NeoWs cycle done: {Created} new, {Revised} revised, {Unchanged} unchanged", stats.CreatedCount, stats.RevisedCount, stats.UnchangedCount);
    }

    private async Task AddSnapshotAsync(NasaRecord<NearEarthObjectData> record, CancellationToken ct)
    {
        var exists = db.RawSnapshots.Local.Any(snapshot => IsSameSnapshot(snapshot, record))
            || await db.RawSnapshots.AnyAsync(snapshot => snapshot.Source == Source && snapshot.ExternalId == record.ExternalId && snapshot.PayloadHash == record.PayloadHash, ct);
        if (!exists)
            db.RawSnapshots.Add(new RawSnapshot { Source = Source, ExternalId = record.ExternalId, PayloadHash = record.PayloadHash, PayloadJson = record.NormalizedJson });
    }

    private static bool IsSameSnapshot(RawSnapshot snapshot, NasaRecord<NearEarthObjectData> record) =>
        snapshot.Source == Source && snapshot.ExternalId == record.ExternalId && snapshot.PayloadHash == record.PayloadHash;

    private async Task EnrichAsync(List<NearEarthObject> changed, CancellationToken ct)
    {
        var candidates = changed
            .Where(neo => neo.Risk >= RiskLevel.Moderate && neo.OrbitClass is null)
            .OrderByDescending(neo => neo.Risk)
            .Take(_options.MaxLookupsPerRun);

        foreach (var neo in candidates)
        {
            try
            {
                if (await neoWs.LookupAsync(neo.ExternalId, ct) is { } lookup) neo.EnrichOrbit(lookup.OrbitClass);
            }
            catch (NasaBudgetExceededException)
            {
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "NeoWs lookup failed for {NeoId}; continuing without enrichment", neo.ExternalId);
            }
        }
    }
}
