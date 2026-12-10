namespace SpaceWeather.Application.Contracts;

public abstract record IntegrationEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTime OccurredAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed record AlertRaisedIntegrationEvent(AlertDto Alert) : IntegrationEvent;

public sealed record AlertAcknowledgedIntegrationEvent(Guid AlertId, string AcknowledgedBy, DateTime AcknowledgedAtUtc) : IntegrationEvent;

public sealed record TelemetryUpdatedIntegrationEvent(
    string Source,
    ConditionDto Condition,
    IReadOnlyList<SolarEventDto> SolarEvents,
    IReadOnlyList<NeoDto> NearEarthObjects,
    int Created,
    int Revised,
    IReadOnlyList<CheckpointDto> Checkpoints) : IntegrationEvent;

public union SpaceWeatherIntegrationEvent(
    AlertRaisedIntegrationEvent,
    AlertAcknowledgedIntegrationEvent,
    TelemetryUpdatedIntegrationEvent);

public static class IntegrationEventTypes
{
    public static readonly IReadOnlyDictionary<string, Type> ByName = new Dictionary<string, Type>
    {
        [nameof(AlertRaisedIntegrationEvent)] = typeof(AlertRaisedIntegrationEvent),
        [nameof(AlertAcknowledgedIntegrationEvent)] = typeof(AlertAcknowledgedIntegrationEvent),
        [nameof(TelemetryUpdatedIntegrationEvent)] = typeof(TelemetryUpdatedIntegrationEvent),
    };

    public static SpaceWeatherIntegrationEvent Wrap(IntegrationEvent integrationEvent) => integrationEvent switch
    {
        AlertRaisedIntegrationEvent raised => raised,
        AlertAcknowledgedIntegrationEvent acknowledged => acknowledged,
        TelemetryUpdatedIntegrationEvent telemetryUpdated => telemetryUpdated,
        _ => throw new NotSupportedException($"Unknown integration event {integrationEvent.GetType().Name}"),
    };
}
