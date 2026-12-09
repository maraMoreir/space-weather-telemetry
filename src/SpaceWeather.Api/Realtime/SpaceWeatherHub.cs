using Microsoft.AspNetCore.SignalR;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;

namespace SpaceWeather.Api.Realtime;

/// <summary>Strongly-typed client contract: what the server pushes.</summary>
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

/// <summary>
/// Clients join "all-telemetry" automatically; "critical-alerts" is opt-in (e.g. a pager/wallboard that only wants Critical).
/// </summary>
public sealed class SpaceWeatherHub : Hub<ISpaceWeatherClient>
{
    public const string Path = "/hubs/space-weather";

    public override async Task OnConnectedAsync()
    {
        var only = Context.GetHttpContext()?.Request.Query["groups"].ToString();
        var groups = string.IsNullOrWhiteSpace(only)
            ? [HubGroups.AllTelemetry]
            : only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(HubGroups.Known.Contains);
        foreach (var g in groups) await Groups.AddToGroupAsync(Context.ConnectionId, g);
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
    public async Task NewAlertAsync(AlertDto alert, CancellationToken ct)
    {
        await hub.Clients.Group(HubGroups.AllTelemetry).OnNewAlert(alert);
        if (alert.Level == "Critical")
            await hub.Clients.Group(HubGroups.CriticalAlerts).OnNewAlert(alert);
    }

    public Task AlertAcknowledgedAsync(AlertAcknowledgedIntegrationEvent ack, CancellationToken ct) =>
        hub.Clients.Groups(HubGroups.AllTelemetry, HubGroups.CriticalAlerts).OnAlertAcknowledged(ack);

    public Task TelemetryUpdatedAsync(TelemetryUpdatedIntegrationEvent update, CancellationToken ct) =>
        hub.Clients.Group(HubGroups.AllTelemetry).OnTelemetryUpdated(update);
}
