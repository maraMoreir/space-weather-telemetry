using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Infrastructure.Nasa;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Infrastructure.Ingestion;

/// <summary>One DONKI ingestion cycle: FLR, CME, GST → upsert (idempotent) → assess → composite → outbox, single commit.</summary>
public sealed class DonkiIngestionService(
    SpaceWeatherDbContext db,
    IDonkiClient donki,
    SpaceWeatherRiskEngine engine,
    SpaceWeatherTelemetry telemetry,
    IOptions<IngestionOptions> options,
    TimeProvider clock,
    ILogger<DonkiIngestionService> logger)
{
    private readonly DonkiIngestionOptions _opt = options.Value.Donki;

    public async Task RunAsync(CancellationToken ct)
    {
        using var activity = SpaceWeatherTelemetry.ActivitySource.StartActivity("donki.ingest");
        var changed = new List<SolarEvent>();
        var stats = new IngestionStats();

        await IngestKindAsync(SolarEventKind.FLR, (s, e) => donki.GetFlaresAsync(s, e, ct),
            r => SolarFlare.Create(r.Data, r.PayloadHash), (ev, r) => ((SolarFlare)ev).Revise(r.Data, r.PayloadHash), changed, stats, ct);
        await IngestKindAsync(SolarEventKind.CME, (s, e) => donki.GetCmesAsync(s, e, ct),
            r => CoronalMassEjection.Create(r.Data, r.PayloadHash), (ev, r) => ((CoronalMassEjection)ev).Revise(r.Data, r.PayloadHash), changed, stats, ct);
        await IngestKindAsync(SolarEventKind.GST, (s, e) => donki.GetStormsAsync(s, e, ct),
            r => GeomagneticStorm.Create(r.Data, r.PayloadHash), (ev, r) => ((GeomagneticStorm)ev).Revise(r.Data, r.PayloadHash), changed, stats, ct);

        // Composite rule evaluation over the recent window (persisted + newly tracked events).
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now.AddHours(-engine.Policy.CompositeWindowHours);
        await db.SolarEvents.Where(e => e.StartTimeUtc >= since).LoadAsync(ct);
        var recent = db.SolarEvents.Local.Where(e => e.StartTimeUtc >= since).ToList();

        var condition = await db.Conditions.FindAsync([SpaceWeatherCondition.GlobalId], ct);
        if (condition is null)
        {
            condition = SpaceWeatherCondition.CreateGlobal();
            db.Conditions.Add(condition);
        }
        var previousLevel = condition.Level;
        condition.Apply(engine.AssessSituation(recent));

        if (stats.HasChanges || condition.Level != previousLevel)
        {
            db.Enqueue(new TelemetryUpdatedIntegrationEvent(
                "DONKI", condition.ToDto(),
                [.. changed.OrderByDescending(e => e.StartTimeUtc).Take(100).Select(e => e.ToDto())], [],
                stats.CreatedCount, stats.RevisedCount, db.CheckpointSnapshot()));
        }

        await db.SaveChangesAsync(ct);
        activity?.SetTag("ingest.created", stats.CreatedCount);
        activity?.SetTag("ingest.revised", stats.RevisedCount);
        logger.LogInformation("DONKI cycle done: {Created} new, {Revised} revised, {Unchanged} unchanged; condition {Level}",
            stats.CreatedCount, stats.RevisedCount, stats.UnchangedCount, condition.Level);
    }

    private async Task IngestKindAsync<TData>(
        SolarEventKind kind,
        Func<DateOnly, DateOnly, Task<IReadOnlyList<NasaRecord<TData>>>> fetch,
        Func<NasaRecord<TData>, SolarEvent> create,
        Action<SolarEvent, NasaRecord<TData>> revise,
        List<SolarEvent> changed,
        IngestionStats stats,
        CancellationToken ct)
    {
        var source = $"DONKI/{kind}";
        var checkpoint = await GetCheckpointAsync(source, ct);
        var window = IngestionWindow.ForDonki(checkpoint.LastWindowEndUtc, clock.GetUtcNow().UtcDateTime,
            _opt.InitialLookbackDays, _opt.OverlapDays, _opt.MaxWindowDays);

        using var activity = SpaceWeatherTelemetry.ActivitySource.StartActivity($"donki.ingest.{kind}");
        activity?.SetTag("window.start", window.Start.ToString("O"));
        activity?.SetTag("window.end", window.End.ToString("O"));
        var sw = Stopwatch.StartNew();
        var outcome = "success";
        try
        {
            var records = await fetch(window.Start, window.End);
            var ids = records.Select(r => r.ExternalId).ToList();
            var existing = await db.SolarEvents.Where(e => e.Kind == kind && ids.Contains(e.ExternalId))
                .ToDictionaryAsync(e => e.ExternalId, ct);

            foreach (var record in records)
            {
                UpsertOutcome result;
                SolarEvent entity;
                if (!existing.TryGetValue(record.ExternalId, out var current))
                {
                    entity = create(record);
                    db.SolarEvents.Add(entity);
                    existing[record.ExternalId] = entity;
                    result = new Created(record.ExternalId);
                }
                else if (current.HasSamePayload(record.PayloadHash))
                {
                    stats.Track(new Unchanged(record.ExternalId));
                    telemetry.IngestedRecords.Add(1, new("source", source), new("outcome", "unchanged"));
                    continue; // idempotent: same external id + same normalized payload ⇒ nothing to do
                }
                else
                {
                    entity = current;
                    revise(entity, record);
                    result = new Revised(record.ExternalId, entity.Revision);
                }

                await AddSnapshotAsync(source, record.ExternalId, record.PayloadHash, record.NormalizedJson, ct);
                entity.ApplyAssessment(engine.Assess(entity));
                changed.Add(entity);
                stats.Track(result);
                telemetry.IngestedRecords.Add(1, new("source", source), new("outcome", result is Created ? "created" : "revised"));
            }

            checkpoint.MarkSuccess(window.Start, window.End, records.Count);
        }
        catch (NasaBudgetExceededException ex)
        {
            outcome = "skipped";
            checkpoint.MarkSkipped($"Skipped: {ex.Message}");
            logger.LogWarning("{Source} cycle skipped: {Reason}", source, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            outcome = "failure";
            checkpoint.MarkFailure($"{ex.GetType().Name}: {ex.Message}");
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "DONKI {Kind} ingestion failed for window {Start}..{End}", kind, window.Start, window.End);
        }
        finally
        {
            telemetry.IngestDuration.Record(sw.Elapsed.TotalMilliseconds, new("source", source), new("outcome", outcome));
        }
    }

    private async Task<IngestionCheckpoint> GetCheckpointAsync(string source, CancellationToken ct)
    {
        var checkpoint = await db.Checkpoints.FindAsync([source], ct);
        if (checkpoint is null)
        {
            checkpoint = new IngestionCheckpoint { Source = source };
            db.Checkpoints.Add(checkpoint);
        }
        return checkpoint;
    }

    private async Task AddSnapshotAsync(string source, string externalId, string hash, string json, CancellationToken ct)
    {
        var exists = db.RawSnapshots.Local.Any(s => s.Source == source && s.ExternalId == externalId && s.PayloadHash == hash)
            || await db.RawSnapshots.AnyAsync(s => s.Source == source && s.ExternalId == externalId && s.PayloadHash == hash, ct);
        if (!exists)
            db.RawSnapshots.Add(new RawSnapshot { Source = source, ExternalId = externalId, PayloadHash = hash, PayloadJson = json });
    }
}
