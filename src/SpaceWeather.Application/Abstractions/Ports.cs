using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.SolarEvents;

namespace SpaceWeather.Application.Abstractions;

/// <summary>A record fetched from NASA, already translated (anti-corruption layer) plus its normalized payload + hash.</summary>
public sealed record NasaRecord<TData>(string ExternalId, TData Data, string NormalizedJson, string PayloadHash);

public interface IDonkiClient
{
    Task<IReadOnlyList<NasaRecord<SolarFlareData>>> GetFlaresAsync(DateOnly start, DateOnly end, CancellationToken ct);
    Task<IReadOnlyList<NasaRecord<CmeData>>> GetCmesAsync(DateOnly start, DateOnly end, CancellationToken ct);
    Task<IReadOnlyList<NasaRecord<GeomagneticStormData>>> GetStormsAsync(DateOnly start, DateOnly end, CancellationToken ct);
}

public sealed record NeoLookupResult(string ExternalId, string? OrbitClass);

public interface INeoWsClient
{
    Task<IReadOnlyList<NasaRecord<NearEarthObjectData>>> GetFeedAsync(DateOnly start, DateOnly end, CancellationToken ct);
    Task<NeoLookupResult?> LookupAsync(string neoReferenceId, CancellationToken ct);
}

/// <summary>Transport for integration events (in-process channel or RabbitMQ).</summary>
public interface IIntegrationEventBus
{
    Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken ct);
}

/// <summary>Pushes events to connected real-time clients (SignalR lives in the host).</summary>
public interface IRealtimeNotifier
{
    Task NewAlertAsync(AlertDto alert, CancellationToken ct);
    Task AlertAcknowledgedAsync(AlertAcknowledgedIntegrationEvent ack, CancellationToken ct);
    Task TelemetryUpdatedAsync(TelemetryUpdatedIntegrationEvent update, CancellationToken ct);
}
