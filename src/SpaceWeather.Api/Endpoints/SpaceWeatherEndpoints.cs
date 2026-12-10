using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SpaceWeather.Api.Security;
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
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;

    public static IEndpointRouteBuilder MapSpaceWeatherApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("Space Weather").RequireAuthorization(Policies.Read);

        api.MapGet("/telemetry/overview", (SpaceWeatherQueries queries, CancellationToken ct) => queries.GetOverviewAsync(ct))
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
        [AsParameters] SolarQuery query, SpaceWeatherQueries queries, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        SolarEventKind? kind = null;
        if (query.Type is { Length: > 0 } typeText)
        {
            if (Enum.TryParse<SolarEventKind>(typeText, ignoreCase: true, out var parsedKind)) kind = parsedKind;
            else errors["type"] = ["Use CME, GST or FLR."];
        }
        var minRisk = ParseRisk(query.Severity, "severity", errors);
        var (page, pageSize) = ValidatePaging(query.Page, query.PageSize, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(await queries.GetSolarEventsAsync(new SolarEventFilter(kind, minRisk, query.From, query.To, page, pageSize), ct));
    }

    private static async Task<Results<Ok<PagedResult<NeoDto>>, ValidationProblem>> GetNeosAsync(
        [AsParameters] NeoQuery query, SpaceWeatherQueries queries, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var minRisk = ParseRisk(query.MinRisk, "minRisk", errors);
        if (query.MaxLunarDistance is <= 0) errors["maxLunarDistance"] = ["Must be > 0."];
        var (page, pageSize) = ValidatePaging(query.Page, query.PageSize, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(await queries.GetNeosAsync(
            new NeoFilter(minRisk, query.HazardousOnly, query.MaxLunarDistance, query.From, query.To, page, pageSize), ct));
    }

    private static async Task<Results<Ok<PagedResult<AlertDto>>, ValidationProblem>> GetAlertsAsync(
        [AsParameters] AlertQuery query, SpaceWeatherQueries queries, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var minLevel = ParseRisk(query.Level, "level", errors);
        AlertCategory? category = null;
        if (query.Category is { Length: > 0 } categoryText)
        {
            if (Enum.TryParse<AlertCategory>(categoryText, ignoreCase: true, out var parsedCategory)) category = parsedCategory;
            else errors["category"] = [$"Use one of: {string.Join(", ", Enum.GetNames<AlertCategory>())}."];
        }
        var (page, pageSize) = ValidatePaging(query.Page, query.PageSize, errors);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);

        return TypedResults.Ok(await queries.GetAlertsAsync(new AlertFilter(minLevel, query.Acknowledged, category, query.From, query.To, page, pageSize), ct));
    }

    private static async Task<Results<Ok<AlertDto>, NotFound>> AcknowledgeAsync(
        Guid id, ClaimsPrincipal user, SpaceWeatherDbContext db, CancellationToken ct)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(alert => alert.Id == id, ct);
        if (alert is null) return TypedResults.NotFound();
        alert.Acknowledge(GetDisplayName(user));
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(alert.ToDto());
    }

    private static string GetDisplayName(ClaimsPrincipal user) =>
        user.Identity?.Name
        ?? user.FindFirst("name")?.Value
        ?? user.Claims.FirstOrDefault(claim => claim.Type.EndsWith("/name", StringComparison.Ordinal))?.Value
        ?? user.FindFirst("email")?.Value
        ?? user.FindFirst("sub")?.Value
        ?? "operator";

    private static RiskLevel? ParseRisk(string? value, string field, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (RiskLevel.TryParse(value, out var level)) return level;
        errors[field] = ["Use Low, Moderate, High or Critical."];
        return null;
    }

    private static (int Page, int PageSize) ValidatePaging(int? requestedPage, int? requestedPageSize, Dictionary<string, string[]> errors)
    {
        var page = requestedPage ?? 1;
        var pageSize = requestedPageSize ?? DefaultPageSize;
        if (page < 1) errors["page"] = ["Must be ≥ 1."];
        if (pageSize is < 1 or > MaxPageSize) errors["pageSize"] = [$"Must be between 1 and {MaxPageSize}."];
        return (page, pageSize);
    }
}
