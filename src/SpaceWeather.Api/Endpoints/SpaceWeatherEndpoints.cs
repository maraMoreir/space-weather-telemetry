using Microsoft.AspNetCore.Http.HttpResults;
using System.Security.Claims;
using SpaceWeather.Api.Security;
using Microsoft.EntityFrameworkCore;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Persistence;
using SpaceWeather.Infrastructure.Queries;

namespace SpaceWeather.Api.Endpoints;

public sealed record SolarQuery(string? Type, string? Severity, DateTime? From, DateTime? To, int? Page, int? PageSize);
public sealed record NeoQuery(string? MinRisk, bool? HazardousOnly, double? MaxLunarDistance, DateTime? From, DateTime? To, int? Page, int? PageSize);
public sealed record AlertQuery(string? Level, bool? Acknowledged, string? Category, DateTime? From, DateTime? To, int? Page, int? PageSize);

public static class SpaceWeatherEndpoints
{
    public static IEndpointRouteBuilder MapSpaceWeatherApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("Space Weather").RequireAuthorization(Policies.Read);

        api.MapGet("/telemetry/overview", (SpaceWeatherQueries q, CancellationToken ct) => q.GetOverviewAsync(ct))
            .WithName("GetTelemetryOverview")
            .WithSummary("Current composite risk and latest events per category.");

        api.MapGet("/events/solar", GetSolarAsync)
            .WithName("GetSolarEvents")
            .WithSummary("Solar events filtered by type (CME, GST, FLR), minimum severity and period.");

        api.MapGet("/events/neos", GetNeosAsync)
            .WithName("GetNearEarthObjects")
            .WithSummary("Near-Earth objects filtered by risk and proximity (lunar distances).");

        api.MapGet("/alerts", GetAlertsAsync)
            .WithName("GetAlerts")
            .WithSummary("Alert history with acknowledgement state.");

        api.MapPost("/alerts/{id:guid}/acknowledge", AcknowledgeAsync)
            .RequireAuthorization(Policies.Operate)
            .WithName("AcknowledgeAlert")
            .WithSummary("Acknowledge an alert (broadcast to connected dashboards).");

        return app;
    }

    private static async Task<Results<Ok<PagedResult<SolarEventDto>>, ValidationProblem>> GetSolarAsync(
        [AsParameters] SolarQuery query, SpaceWeatherQueries q, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        SolarEventKind? kind = null;
        if (query.Type is { Length: > 0 } t)
        {
            if (Enum.TryParse<SolarEventKind>(t, ignoreCase: true, out var k)) kind = k;
            else errors["type"] = ["Use CME, GST or FLR."];
        }
        var min = ParseRisk(query.Severity, "severity", errors);
        var (page, size) = Paging(query.Page, query.PageSize, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(await q.GetSolarEventsAsync(new SolarEventFilter(kind, min, query.From, query.To, page, size), ct));
    }

    private static async Task<Results<Ok<PagedResult<NeoDto>>, ValidationProblem>> GetNeosAsync(
        [AsParameters] NeoQuery query, SpaceWeatherQueries q, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var min = ParseRisk(query.MinRisk, "minRisk", errors);
        if (query.MaxLunarDistance is <= 0) errors["maxLunarDistance"] = ["Must be > 0."];
        var (page, size) = Paging(query.Page, query.PageSize, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(await q.GetNeosAsync(
            new NeoFilter(min, query.HazardousOnly, query.MaxLunarDistance, query.From, query.To, page, size), ct));
    }

    private static async Task<Results<Ok<PagedResult<AlertDto>>, ValidationProblem>> GetAlertsAsync(
        [AsParameters] AlertQuery query, SpaceWeatherQueries q, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var min = ParseRisk(query.Level, "level", errors);
        AlertCategory? category = null;
        if (query.Category is { Length: > 0 } c)
        {
            if (Enum.TryParse<AlertCategory>(c, ignoreCase: true, out var cat)) category = cat;
            else errors["category"] = [$"Use one of: {string.Join(", ", Enum.GetNames<AlertCategory>())}."];
        }
        var (page, size) = Paging(query.Page, query.PageSize, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(await q.GetAlertsAsync(new AlertFilter(min, query.Acknowledged, category, query.From, query.To, page, size), ct));
    }

    private static async Task<Results<Ok<AlertDto>, NotFound>> AcknowledgeAsync(
        Guid id, ClaimsPrincipal user, SpaceWeatherDbContext db, CancellationToken ct)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (alert is null) return TypedResults.NotFound();
        // Who acknowledged comes from the validated token, never from the request body.
        alert.Acknowledge(user.Identity?.Name
            ?? user.FindFirst("name")?.Value
            ?? user.Claims.FirstOrDefault(c => c.Type.EndsWith("/name", StringComparison.Ordinal))?.Value // Auth0 namespaced claim
            ?? user.FindFirst("email")?.Value
            ?? user.FindFirst("sub")?.Value
            ?? "operator");
        await db.SaveChangesAsync(ct); // AlertAcknowledged → outbox → SignalR
        return TypedResults.Ok(alert.ToDto());
    }

    private static RiskLevel? ParseRisk(string? value, string field, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (RiskLevel.TryParse(value, out var level)) return level;
        errors[field] = ["Use Low, Moderate, High or Critical."];
        return null;
    }

    private static (int Page, int PageSize) Paging(int? page, int? pageSize, Dictionary<string, string[]> errors)
    {
        var p = page ?? 1;
        var s = pageSize ?? 50;
        if (p < 1) errors["page"] = ["Must be ≥ 1."];
        if (s is < 1 or > 200) errors["pageSize"] = ["Must be between 1 and 200."];
        return (p, s);
    }
}
