using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Events;

public sealed record CriticalSpaceWeatherDetected(
    SolarEventKind? Kind,
    string? ExternalId,
    RiskLevel PreviousLevel,
    IReadOnlyList<string> Factors,
    DateTime EventTimeUtc) : DomainEvent;

public sealed record HazardousApproachIdentified(
    Guid NearEarthObjectId,
    string ExternalId,
    string Name,
    RiskLevel Level,
    RiskLevel PreviousLevel,
    double MissDistanceLunar,
    double RelativeVelocityKmS,
    DateTime ApproachTimeUtc,
    IReadOnlyList<string> Factors) : DomainEvent;

public sealed record SolarEventRiskChanged(
    Guid SolarEventId,
    string ExternalId,
    SolarEventKind Kind,
    RiskLevel PreviousLevel,
    RiskLevel CurrentLevel,
    IReadOnlyList<string> Factors,
    DateTime EventTimeUtc) : DomainEvent;

public sealed record SpaceWeatherConditionChanged(
    RiskLevel PreviousLevel,
    RiskLevel CurrentLevel,
    IReadOnlyList<string> Factors) : DomainEvent;

public sealed record SpaceWeatherAlertRaised(Guid AlertId, RiskLevel Level) : DomainEvent;

public sealed record SpaceWeatherAlertAcknowledged(Guid AlertId, string AcknowledgedBy) : DomainEvent;
