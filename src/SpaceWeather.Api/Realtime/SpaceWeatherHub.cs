using Microsoft.AspNetCore.SignalR;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Api.Realtime;

public interface ISpaceWeatherClient
{
    Task OnNewAlert(AlertDto alert);
    Task OnAlertAcknowledged(AlertAcknowledgedIntegrationEvent acknowledgement);
    Task OnTelemetryUpdated(TelemetryUpdatedIntegrationEvent update);
}

public static class HubGroups
{
    public const string AllTelemetry = "all-telemetry";
    public const string CriticalAlerts = "critical-alerts";

    public static readonly IReadOnlySet<string> Known = (HashSet<string>)[with(StringComparer.Ordinal), AllTelemetry, CriticalAlerts];
}

public sealed class SpaceWeatherHub : Hub<ISpaceWeatherClient>
{
    public const string Path = "/hubs/space-weather";

    public override async Task OnConnectedAsync()
    {
        var requestedGroups = Context.GetHttpContext()?.Request.Query["groups"].ToString();
        var groups = string.IsNullOrWhiteSpace(requestedGroups)
            ? [HubGroups.AllTelemetry]
            : requestedGroups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(HubGroups.Known.Contains);
        foreach (var group in groups) await Groups.AddToGroupAsync(Context.ConnectionId, group);
        await base.OnConnectedAsync();
    }

    public async Task Subscribe(string group)
    {
        if (!HubGroups.Known.Contains(group)) throw new HubException($"Unknown group '{group}'.");
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
    }

    public Task Unsubscribe(string group) => Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
}

public sealed class SignalRRealtimeNotifier(IHubContext<SpaceWeatherHub, ISpaceWeatherClient> hub) : IRealtimeNotifier
{
    public Task NewAlertAsync(AlertDto alert, CancellationToken ct) =>
        alert.Level == RiskLevel.Critical.Name
            ? hub.Clients.Groups(HubGroups.AllTelemetry, HubGroups.CriticalAlerts).OnNewAlert(alert)
            : hub.Clients.Group(HubGroups.AllTelemetry).OnNewAlert(alert);

    public Task AlertAcknowledgedAsync(AlertAcknowledgedIntegrationEvent acknowledged, CancellationToken ct) =>
        hub.Clients.Groups(HubGroups.AllTelemetry, HubGroups.CriticalAlerts).OnAlertAcknowledged(acknowledged);

    public Task TelemetryUpdatedAsync(TelemetryUpdatedIntegrationEvent update, CancellationToken ct) =>
        hub.Clients.Group(HubGroups.AllTelemetry).OnTelemetryUpdated(update);
}
