using SpaceWeather.Application.Contracts;

namespace SpaceWeather.Application.Abstractions;

public sealed class IntegrationEventRouter(IRealtimeNotifier notifier)
{
    public Task RouteAsync(SpaceWeatherIntegrationEvent message, CancellationToken ct) => message switch
    {
        AlertRaisedIntegrationEvent raised => notifier.NewAlertAsync(raised.Alert, ct),
        AlertAcknowledgedIntegrationEvent acknowledged => notifier.AlertAcknowledgedAsync(acknowledged, ct),
        TelemetryUpdatedIntegrationEvent update => notifier.TelemetryUpdatedAsync(update, ct),
    };
}
