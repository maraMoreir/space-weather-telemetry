namespace SpaceWeather.Application.Contracts;

/// <summary>Messages persisted in the outbox and published to the bus (in-process or RabbitMQ).</summary>
public abstract record IntegrationEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTime OccurredAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed record AlertRaisedIntegrationEvent(AlertDto Alert) : IntegrationEvent;

public sealed record AlertAcknowledgedIntegrationEvent(Guid AlertId, string AcknowledgedBy, DateTime AcknowledgedAtUtc) : IntegrationEvent;

/// <summary>Only the deltas of an ingestion cycle: what was created/changed and the resulting composite condition.</summary>
public sealed record TelemetryUpdatedIntegrationEvent(
    string Source,
    ConditionDto Condition,
    IReadOnlyList<SolarEventDto> SolarEvents,
    IReadOnlyList<NeoDto> NearEarthObjects,
    int Created,
    int Revised,
    IReadOnlyList<CheckpointDto> Checkpoints) : IntegrationEvent;

/// <summary>Closed set of integration events (C# 15 union): routing is exhaustive at compile time.</summary>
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

    public static SpaceWeatherIntegrationEvent Wrap(IntegrationEvent e) => e switch
    {
        AlertRaisedIntegrationEvent a => a,
        AlertAcknowledgedIntegrationEvent a => a,
        TelemetryUpdatedIntegrationEvent t => t,
        _ => throw new NotSupportedException($"Unknown integration event {e.GetType().Name}"),
    };
}
