using System.Diagnostics;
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

/// <summary>One NeoWs cycle: feed (≤7 days) → idempotent upsert → assess → lookup enrichment for risky objects → outbox.</summary>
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
    private readonly NeoWsIngestionOptions _opt = options.Value.NeoWs;

    public async Task RunAsync(CancellationToken ct)
    {
        using var activity = SpaceWeatherTelemetry.ActivitySource.StartActivity("neows.ingest");
        var checkpoint = await db.Checkpoints.FindAsync([Source], ct);
        if (checkpoint is null)
        {
            checkpoint = new IngestionCheckpoint { Source = Source };
            db.Checkpoints.Add(checkpoint);
        }

        var window = IngestionWindow.ForNeoWs(clock.GetUtcNow().UtcDateTime, _opt.OverlapDays, _opt.LookAheadDays);
        var stats = new IngestionStats();
        var changed = new List<NearEarthObject>();
        var sw = Stopwatch.StartNew();
        var outcome = "success";

        try
        {
            var records = await neoWs.GetFeedAsync(window.Start, window.End, ct);
            var ids = records.Select(r => r.ExternalId).ToList();
            var existing = await db.NearEarthObjects.Where(n => ids.Contains(n.ExternalId)).ToDictionaryAsync(n => n.ExternalId, ct);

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

                if (!await db.RawSnapshots.AnyAsync(s => s.Source == Source && s.ExternalId == record.ExternalId && s.PayloadHash == record.PayloadHash, ct))
                    db.RawSnapshots.Add(new RawSnapshot { Source = Source, ExternalId = record.ExternalId, PayloadHash = record.PayloadHash, PayloadJson = record.NormalizedJson });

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
                db.Enqueue(new TelemetryUpdatedIntegrationEvent(
                    "NeoWs",
                    condition?.ToDto() ?? new ConditionDto(RiskLevel.Low.Name, ["Awaiting first DONKI cycle"], DateTime.UtcNow),
                    [],
                    [.. changed.OrderBy(n => n.Approach.MissDistanceKm).Take(100).Select(n => n.ToDto())],
                    stats.CreatedCount, stats.RevisedCount, db.CheckpointSnapshot()));
            }
        }
        catch (NasaBudgetExceededException ex)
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
            telemetry.IngestDuration.Record(sw.Elapsed.TotalMilliseconds, new("source", Source), new("outcome", outcome));
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("NeoWs cycle done: {Created} new, {Revised} revised, {Unchanged} unchanged", stats.CreatedCount, stats.RevisedCount, stats.UnchangedCount);
    }

    /// <summary>Uses the lookup endpoint (rate-limit aware: capped per run) to add orbit class for risky objects.</summary>
    private async Task EnrichAsync(List<NearEarthObject> changed, CancellationToken ct)
    {
        var candidates = changed
            .Where(n => n.Risk >= RiskLevel.Moderate && n.OrbitClass is null)
            .OrderByDescending(n => n.Risk)
            .Take(_opt.MaxLookupsPerRun);

        foreach (var neo in candidates)
        {
            try
            {
                if (await neoWs.LookupAsync(neo.ExternalId, ct) is { } lookup) neo.EnrichOrbit(lookup.OrbitClass);
            }
            catch (NasaBudgetExceededException)
            {
                break; // keep the remaining budget for the feed
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "NeoWs lookup failed for {NeoId}; continuing without enrichment", neo.ExternalId);
            }
        }
    }
}
