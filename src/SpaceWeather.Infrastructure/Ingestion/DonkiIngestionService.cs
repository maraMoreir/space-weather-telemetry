using System.Diagnostics;
using System.Net;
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

public sealed class DonkiIngestionService(
    SpaceWeatherDbContext db,
    IDonkiClient donki,
    SpaceWeatherRiskEngine engine,
    SpaceWeatherTelemetry telemetry,
    IOptions<IngestionOptions> options,
    TimeProvider clock,
    ILogger<DonkiIngestionService> logger)
{
    private const int MaxEventsPerUpdate = 100;

    private readonly DonkiIngestionOptions _options = options.Value.Donki;

    public async Task RunAsync(CancellationToken ct)
    {
        using var activity = SpaceWeatherTelemetry.ActivitySource.StartActivity("donki.ingest");
        var changed = new List<SolarEvent>();
        var stats = new IngestionStats();

        await IngestKindAsync(SolarEventKind.FLR,
            (start, end) => donki.GetFlaresAsync(start, end, ct),
            record => SolarFlare.Create(record.Data, record.PayloadHash),
            (solarEvent, record) => ((SolarFlare)solarEvent).Revise(record.Data, record.PayloadHash),
            changed, stats, ct);
        await IngestKindAsync(SolarEventKind.CME,
            (start, end) => donki.GetCmesAsync(start, end, ct),
            record => CoronalMassEjection.Create(record.Data, record.PayloadHash),
            (solarEvent, record) => ((CoronalMassEjection)solarEvent).Revise(record.Data, record.PayloadHash),
            changed, stats, ct);
        await IngestKindAsync(SolarEventKind.GST,
            (start, end) => donki.GetStormsAsync(start, end, ct),
            record => GeomagneticStorm.Create(record.Data, record.PayloadHash),
            (solarEvent, record) => ((GeomagneticStorm)solarEvent).Revise(record.Data, record.PayloadHash),
            changed, stats, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        var since = now.AddHours(-engine.Policy.CompositeWindowHours);
        await db.SolarEvents.Where(solarEvent => solarEvent.StartTimeUtc >= since).LoadAsync(ct);
        var recent = db.SolarEvents.Local.Where(solarEvent => solarEvent.StartTimeUtc >= since).ToList();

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
            db.AddToOutbox(new TelemetryUpdatedIntegrationEvent(
                "DONKI", condition.ToDto(),
                [.. changed.OrderByDescending(solarEvent => solarEvent.StartTimeUtc).Take(MaxEventsPerUpdate).Select(solarEvent => solarEvent.ToDto())], [],
                stats.CreatedCount, stats.RevisedCount, await db.GetCheckpointSnapshotAsync(ct)));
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
            _options.InitialLookbackDays, _options.OverlapDays, _options.MaxWindowDays);

        using var activity = SpaceWeatherTelemetry.ActivitySource.StartActivity($"donki.ingest.{kind}");
        activity?.SetTag("window.start", window.Start.ToString("O"));
        activity?.SetTag("window.end", window.End.ToString("O"));
        var stopwatch = Stopwatch.StartNew();
        var outcome = "success";
        try
        {
            var records = await fetch(window.Start, window.End);
            var ids = records.Select(record => record.ExternalId).ToList();
            var existing = await db.SolarEvents
                .Where(solarEvent => solarEvent.Kind == kind && ids.Contains(solarEvent.ExternalId))
                .ToDictionaryAsync(solarEvent => solarEvent.ExternalId, ct);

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
                    continue;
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
        catch (Exception ex) when (ex is NasaBudgetExceededException or HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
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
            telemetry.IngestDuration.Record(stopwatch.Elapsed.TotalMilliseconds, new("source", source), new("outcome", outcome));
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

    private async Task AddSnapshotAsync(string source, string externalId, string payloadHash, string payloadJson, CancellationToken ct)
    {
        var exists = db.RawSnapshots.Local.Any(snapshot => snapshot.Source == source && snapshot.ExternalId == externalId && snapshot.PayloadHash == payloadHash)
            || await db.RawSnapshots.AnyAsync(snapshot => snapshot.Source == source && snapshot.ExternalId == externalId && snapshot.PayloadHash == payloadHash, ct);
        if (!exists)
            db.RawSnapshots.Add(new RawSnapshot { Source = source, ExternalId = externalId, PayloadHash = payloadHash, PayloadJson = payloadJson });
    }
}
