using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Events;

/// <summary>A solar event (or the composite condition) reached Critical, either as a new event or by escalation.</summary>
public sealed record CriticalSpaceWeatherDetected(
    string Source,
    string? ExternalId,
    RiskLevel PreviousLevel,
    IReadOnlyList<string> Factors,
    DateTime EventTimeUtc) : DomainEvent;

/// <summary>A NEO approach crossed the hazard threshold (High or Critical).</summary>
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

/// <summary>Severity of a single solar event changed (any direction).</summary>
public sealed record SolarEventRiskChanged(
    Guid SolarEventId,
    string ExternalId,
    SolarEventKind Kind,
    RiskLevel PreviousLevel,
    RiskLevel CurrentLevel,
    IReadOnlyList<string> Factors,
    DateTime EventTimeUtc) : DomainEvent;

/// <summary>The overall (composite) space weather condition changed.</summary>
public sealed record SpaceWeatherConditionChanged(
    RiskLevel PreviousLevel,
    RiskLevel CurrentLevel,
    IReadOnlyList<string> Factors) : DomainEvent;

public sealed record SpaceWeatherAlertRaised(Guid AlertId, RiskLevel Level) : DomainEvent;

public sealed record SpaceWeatherAlertAcknowledged(Guid AlertId, string AcknowledgedBy) : DomainEvent;
