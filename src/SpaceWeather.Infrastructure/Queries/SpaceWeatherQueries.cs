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

/// <summary>Read side for the Minimal APIs (no tracking).</summary>
public sealed class SpaceWeatherQueries(SpaceWeatherDbContext db, TimeProvider clock)
{
    public async Task<TelemetryOverviewDto> GetOverviewAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var condition = await db.Conditions.AsNoTracking().FirstOrDefaultAsync(c => c.Id == SpaceWeatherCondition.GlobalId, ct);

        async Task<IReadOnlyList<SolarEventDto>> Latest(SolarEventKind kind) =>
            (await db.SolarEvents.AsNoTracking().Where(e => e.Kind == kind)
                .OrderByDescending(e => e.StartTimeUtc).Take(8).ToListAsync(ct)).Select(e => e.ToDto()).ToList();

        var neos = (await db.NearEarthObjects.AsNoTracking()
                .Where(n => n.Approach.ApproachTimeUtc >= now.AddDays(-1))
                .OrderBy(n => n.Approach.ApproachTimeUtc).Take(200).ToListAsync(ct))
            .OrderByDescending(n => n.Risk).ThenBy(n => n.Approach.MissDistanceKm).Take(25).Select(n => n.ToDto()).ToList();

        var weekAgo = now.AddDays(-7);
        var counts = new OverviewCountsDto(
            await db.Alerts.CountAsync(a => a.AcknowledgedAtUtc == null, ct),
            await db.Alerts.CountAsync(a => a.AcknowledgedAtUtc == null && a.Level == RiskLevel.Critical, ct),
            await db.SolarEvents.CountAsync(e => e.StartTimeUtc >= weekAgo, ct),
            await db.NearEarthObjects.CountAsync(n => n.Approach.ApproachTimeUtc >= now && n.IsPotentiallyHazardous, ct));

        var checkpoints = await db.Checkpoints.AsNoTracking().OrderBy(c => c.Source).ToListAsync(ct);

        return new TelemetryOverviewDto(
            condition?.ToDto() ?? new ConditionDto(RiskLevel.Low.Name, ["Awaiting first ingestion cycle"], now),
            new LatestByCategoryDto(await Latest(SolarEventKind.CME), await Latest(SolarEventKind.GST), await Latest(SolarEventKind.FLR), neos),
            counts,
            [.. checkpoints.Select(c => new CheckpointDto(c.Source, c.LastWindowStartUtc, c.LastWindowEndUtc, c.LastSuccessAtUtc,
                c.LastAttemptAtUtc, c.ConsecutiveFailures, c.ItemsLastRun, c.LastError))],
            now);
    }

    public async Task<PagedResult<SolarEventDto>> GetSolarEventsAsync(SolarEventFilter f, CancellationToken ct)
    {
        var q = db.SolarEvents.AsNoTracking().AsQueryable();
        if (f.Type is { } type) q = q.Where(e => e.Kind == type);
        if (f.MinRisk is { } min) q = q.Where(e => AtLeast(min).Contains(e.Risk));
        if (f.From is { } from) q = q.Where(e => e.StartTimeUtc >= from);
        if (f.To is { } to) q = q.Where(e => e.StartTimeUtc <= to);

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(e => e.StartTimeUtc).Skip((f.Page - 1) * f.PageSize).Take(f.PageSize).ToListAsync(ct);
        return new([.. items.Select(e => e.ToDto())], f.Page, f.PageSize, total);
    }

    public async Task<PagedResult<NeoDto>> GetNeosAsync(NeoFilter f, CancellationToken ct)
    {
        var q = db.NearEarthObjects.AsNoTracking().AsQueryable();
        if (f.MinRisk is { } min) q = q.Where(n => AtLeast(min).Contains(n.Risk));
        if (f.HazardousOnly == true) q = q.Where(n => n.IsPotentiallyHazardous);
        if (f.MaxLunarDistance is { } ld)
        {
            var km = ld * OrbitalApproach.KmPerLunarDistance;
            q = q.Where(n => n.Approach.MissDistanceKm <= km);
        }
        if (f.From is { } from) q = q.Where(n => n.Approach.ApproachTimeUtc >= from);
        if (f.To is { } to) q = q.Where(n => n.Approach.ApproachTimeUtc <= to);

        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(n => n.Approach.ApproachTimeUtc).Skip((f.Page - 1) * f.PageSize).Take(f.PageSize).ToListAsync(ct);
        return new([.. items.Select(n => n.ToDto())], f.Page, f.PageSize, total);
    }

    public async Task<PagedResult<AlertDto>> GetAlertsAsync(AlertFilter f, CancellationToken ct)
    {
        var q = db.Alerts.AsNoTracking().AsQueryable();
        if (f.MinLevel is { } min) q = q.Where(a => AtLeast(min).Contains(a.Level));
        if (f.Acknowledged is { } ack) q = ack ? q.Where(a => a.AcknowledgedAtUtc != null) : q.Where(a => a.AcknowledgedAtUtc == null);
        if (f.Category is { } cat) q = q.Where(a => a.Category == cat);
        if (f.From is { } from) q = q.Where(a => a.RaisedAtUtc >= from);
        if (f.To is { } to) q = q.Where(a => a.RaisedAtUtc <= to);

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(a => a.RaisedAtUtc).Skip((f.Page - 1) * f.PageSize).Take(f.PageSize).ToListAsync(ct);
        return new([.. items.Select(a => a.ToDto())], f.Page, f.PageSize, total);
    }

    private static List<RiskLevel> AtLeast(RiskLevel min) => [.. RiskLevel.All.Where(l => l >= min)];
}
