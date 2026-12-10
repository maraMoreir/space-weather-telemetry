using Microsoft.EntityFrameworkCore;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Infrastructure.Queries;

public sealed record SolarEventFilter(SolarEventKind? Type, RiskLevel? MinRisk, DateTime? From, DateTime? To, int Page, int PageSize);
public sealed record NeoFilter(RiskLevel? MinRisk, bool? HazardousOnly, double? MaxLunarDistance, DateTime? From, DateTime? To, int Page, int PageSize);
public sealed record AlertFilter(RiskLevel? MinLevel, bool? Acknowledged, AlertCategory? Category, DateTime? From, DateTime? To, int Page, int PageSize);

public sealed class SpaceWeatherQueries(SpaceWeatherDbContext db, TimeProvider clock)
{
    private const int LatestEventsPerKind = 8;
    private const int OverviewNeoCount = 25;

    public async Task<TelemetryOverviewDto> GetOverviewAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var condition = await db.Conditions.AsNoTracking().FirstOrDefaultAsync(condition => condition.Id == SpaceWeatherCondition.GlobalId, ct);

        var yesterday = now.AddDays(-1);
        var upcomingNeos = await db.NearEarthObjects.AsNoTracking()
            .Where(neo => neo.Approach.ApproachTimeUtc >= yesterday)
            .OrderByDescending(neo => neo.Risk)
            .ThenBy(neo => neo.Approach.MissDistanceKm)
            .Take(OverviewNeoCount)
            .ToListAsync(ct);

        var weekAgo = now.AddDays(-7);
        var counts = new OverviewCountsDto(
            await db.Alerts.CountAsync(alert => alert.AcknowledgedAtUtc == null, ct),
            await db.Alerts.CountAsync(alert => alert.AcknowledgedAtUtc == null && alert.Level == RiskLevel.Critical, ct),
            await db.SolarEvents.CountAsync(solarEvent => solarEvent.StartTimeUtc >= weekAgo, ct),
            await db.NearEarthObjects.CountAsync(neo => neo.Approach.ApproachTimeUtc >= now && neo.IsPotentiallyHazardous, ct));

        var checkpoints = await db.Checkpoints.AsNoTracking().OrderBy(checkpoint => checkpoint.Source).ToListAsync(ct);

        return new TelemetryOverviewDto(
            condition?.ToDto() ?? new ConditionDto(RiskLevel.Low.Name, ["Awaiting first ingestion cycle"], now),
            new LatestByCategoryDto(
                await GetLatestByKindAsync(SolarEventKind.CME, ct),
                await GetLatestByKindAsync(SolarEventKind.GST, ct),
                await GetLatestByKindAsync(SolarEventKind.FLR, ct),
                [.. upcomingNeos.Select(neo => neo.ToDto())]),
            counts,
            [.. checkpoints.Select(checkpoint => new CheckpointDto(
                checkpoint.Source, checkpoint.LastWindowStartUtc, checkpoint.LastWindowEndUtc, checkpoint.LastSuccessAtUtc,
                checkpoint.LastAttemptAtUtc, checkpoint.ConsecutiveFailures, checkpoint.ItemsLastRun, checkpoint.LastError))],
            now);
    }

    public async Task<PagedResult<SolarEventDto>> GetSolarEventsAsync(SolarEventFilter filter, CancellationToken ct)
    {
        var query = db.SolarEvents.AsNoTracking().AsQueryable();
        if (filter.Type is { } kind) query = query.Where(solarEvent => solarEvent.Kind == kind);
        if (filter.MinRisk is { } minRisk) query = query.Where(solarEvent => AtLeast(minRisk).Contains(solarEvent.Risk));
        if (filter.From is { } from) query = query.Where(solarEvent => solarEvent.StartTimeUtc >= from);
        if (filter.To is { } to) query = query.Where(solarEvent => solarEvent.StartTimeUtc <= to);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(solarEvent => solarEvent.StartTimeUtc)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);
        return new([.. items.Select(solarEvent => solarEvent.ToDto())], filter.Page, filter.PageSize, total);
    }

    public async Task<PagedResult<NeoDto>> GetNeosAsync(NeoFilter filter, CancellationToken ct)
    {
        var query = db.NearEarthObjects.AsNoTracking().AsQueryable();
        if (filter.MinRisk is { } minRisk) query = query.Where(neo => AtLeast(minRisk).Contains(neo.Risk));
        if (filter.HazardousOnly == true) query = query.Where(neo => neo.IsPotentiallyHazardous);
        if (filter.MaxLunarDistance is { } maxLunarDistance)
        {
            var maxDistanceKm = maxLunarDistance * OrbitalApproach.KmPerLunarDistance;
            query = query.Where(neo => neo.Approach.MissDistanceKm <= maxDistanceKm);
        }
        if (filter.From is { } from) query = query.Where(neo => neo.Approach.ApproachTimeUtc >= from);
        if (filter.To is { } to) query = query.Where(neo => neo.Approach.ApproachTimeUtc <= to);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(neo => neo.Approach.ApproachTimeUtc)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);
        return new([.. items.Select(neo => neo.ToDto())], filter.Page, filter.PageSize, total);
    }

    public async Task<PagedResult<AlertDto>> GetAlertsAsync(AlertFilter filter, CancellationToken ct)
    {
        var query = db.Alerts.AsNoTracking().AsQueryable();
        if (filter.MinLevel is { } minLevel) query = query.Where(alert => AtLeast(minLevel).Contains(alert.Level));
        if (filter.Acknowledged is { } acknowledged)
        {
            query = acknowledged
                ? query.Where(alert => alert.AcknowledgedAtUtc != null)
                : query.Where(alert => alert.AcknowledgedAtUtc == null);
        }
        if (filter.Category is { } category) query = query.Where(alert => alert.Category == category);
        if (filter.From is { } from) query = query.Where(alert => alert.RaisedAtUtc >= from);
        if (filter.To is { } to) query = query.Where(alert => alert.RaisedAtUtc <= to);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(alert => alert.RaisedAtUtc)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);
        return new([.. items.Select(alert => alert.ToDto())], filter.Page, filter.PageSize, total);
    }

    private async Task<IReadOnlyList<SolarEventDto>> GetLatestByKindAsync(SolarEventKind kind, CancellationToken ct)
    {
        var latest = await db.SolarEvents.AsNoTracking()
            .Where(solarEvent => solarEvent.Kind == kind)
            .OrderByDescending(solarEvent => solarEvent.StartTimeUtc)
            .Take(LatestEventsPerKind)
            .ToListAsync(ct);
        return [.. latest.Select(solarEvent => solarEvent.ToDto())];
    }

    private static List<RiskLevel> AtLeast(RiskLevel minimum) => [.. RiskLevel.All.Where(level => level >= minimum)];
}
