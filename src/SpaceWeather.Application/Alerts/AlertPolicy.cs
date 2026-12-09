using System.Globalization;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Application.Alerts;

/// <summary>
/// Domain event handler: decides which domain events become persisted <see cref="SpaceWeatherAlert"/>s.
/// Runs inside the same unit of work as the change that raised the event.
/// </summary>
public static class AlertPolicy
{
    public static SpaceWeatherAlert? ToAlert(IDomainEvent domainEvent) => domainEvent switch
    {
        CriticalSpaceWeatherDetected { ExternalId: null } c => SpaceWeatherAlert.Raise(
            AlertCategory.CompositeSpaceWeather, RiskLevel.Critical,
            "CRITICAL space weather conditions",
            "Combined solar activity indicates a severe geomagnetic/radio impact on Earth.",
            null, nameof(CriticalSpaceWeatherDetected), c.Factors, c.EventTimeUtc),

        CriticalSpaceWeatherDetected c => SpaceWeatherAlert.Raise(
            CategoryFor(c.Source), RiskLevel.Critical,
            $"CRITICAL {c.Source.Replace("DONKI/", "")} event {c.ExternalId}",
            $"Event {c.ExternalId} escalated from {c.PreviousLevel} to Critical.",
            c.ExternalId, nameof(CriticalSpaceWeatherDetected), c.Factors, c.EventTimeUtc),

        HazardousApproachIdentified h => SpaceWeatherAlert.Raise(
            AlertCategory.NearEarthObject, h.Level,
            $"Hazardous approach: {h.Name}",
            string.Create(CultureInfo.InvariantCulture,
                $"{h.Name} passes at {h.MissDistanceLunar:0.00} LD, {h.RelativeVelocityKmS:0.0} km/s on {h.ApproachTimeUtc:yyyy-MM-dd HH:mm}Z."),
            h.ExternalId, nameof(HazardousApproachIdentified), h.Factors, h.ApproachTimeUtc),

        // Escalations to High (Critical already covered by CriticalSpaceWeatherDetected).
        SolarEventRiskChanged { CurrentLevel.Severity: 2 } r when r.CurrentLevel > r.PreviousLevel => SpaceWeatherAlert.Raise(
            CategoryFor(r.Kind), r.CurrentLevel,
            $"{Describe(r.Kind)} {r.ExternalId} rated High",
            $"{Describe(r.Kind)} {r.ExternalId} escalated from {r.PreviousLevel} to {r.CurrentLevel}.",
            r.ExternalId, nameof(SolarEventRiskChanged), r.Factors, r.EventTimeUtc),

        SpaceWeatherConditionChanged { CurrentLevel.Severity: 2 } c when c.CurrentLevel > c.PreviousLevel => SpaceWeatherAlert.Raise(
            AlertCategory.CompositeSpaceWeather, c.CurrentLevel,
            "Space weather condition elevated to High",
            $"Composite condition escalated from {c.PreviousLevel} to {c.CurrentLevel}.",
            null, nameof(SpaceWeatherConditionChanged), c.Factors, c.OccurredAtUtc),

        _ => null,
    };

    private static AlertCategory CategoryFor(string source) => source switch
    {
        "DONKI/FLR" => AlertCategory.SolarFlare,
        "DONKI/CME" => AlertCategory.CoronalMassEjection,
        "DONKI/GST" => AlertCategory.GeomagneticStorm,
        _ => AlertCategory.CompositeSpaceWeather,
    };

    private static AlertCategory CategoryFor(SolarEventKind kind) => CategoryFor($"DONKI/{kind}");

    private static string Describe(SolarEventKind kind) => kind switch
    {
        SolarEventKind.FLR => "Solar flare",
        SolarEventKind.CME => "CME",
        SolarEventKind.GST => "Geomagnetic storm",
        _ => kind.ToString(),
    };
}
