using System.Globalization;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Application.Alerts;

public static class AlertPolicy
{
    public static SpaceWeatherAlert? ToAlert(IDomainEvent domainEvent) => domainEvent switch
    {
        CriticalSpaceWeatherDetected { ExternalId: null } c => SpaceWeatherAlert.Raise(
            AlertCategory.CompositeSpaceWeather, RiskLevel.Critical,
            "Condições CRÍTICAS de clima espacial",
            "A atividade solar combinada indica impacto geomagnético/de rádio severo na Terra.",
            null, nameof(CriticalSpaceWeatherDetected), c.Factors, c.EventTimeUtc),

        CriticalSpaceWeatherDetected c => SpaceWeatherAlert.Raise(
            CategoryFor(c.Source), RiskLevel.Critical,
            $"CRÍTICO: evento {c.Source.Replace("DONKI/", "")} {c.ExternalId}",
            $"O evento {c.ExternalId} subiu de {Label(c.PreviousLevel)} para {Label(RiskLevel.Critical)}.",
            c.ExternalId, nameof(CriticalSpaceWeatherDetected), c.Factors, c.EventTimeUtc),

        HazardousApproachIdentified h => SpaceWeatherAlert.Raise(
            AlertCategory.NearEarthObject, h.Level,
            $"Aproximação perigosa: {h.Name}",
            string.Create(CultureInfo.InvariantCulture,
                $"{h.Name} passa a {h.MissDistanceLunar:0.00} DL (distâncias lunares), {h.RelativeVelocityKmS:0.0} km/s em {h.ApproachTimeUtc:yyyy-MM-dd HH:mm}Z."),
            h.ExternalId, nameof(HazardousApproachIdentified), h.Factors, h.ApproachTimeUtc),

        SolarEventRiskChanged { CurrentLevel.Severity: 2 } r when r.CurrentLevel > r.PreviousLevel => SpaceWeatherAlert.Raise(
            CategoryFor(r.Kind), r.CurrentLevel,
            $"{Describe(r.Kind)} {r.ExternalId} classificado como {Label(RiskLevel.High)}",
            $"{Describe(r.Kind)} {r.ExternalId} subiu de {Label(r.PreviousLevel)} para {Label(r.CurrentLevel)}.",
            r.ExternalId, nameof(SolarEventRiskChanged), r.Factors, r.EventTimeUtc),

        SpaceWeatherConditionChanged { CurrentLevel.Severity: 2 } c when c.CurrentLevel > c.PreviousLevel => SpaceWeatherAlert.Raise(
            AlertCategory.CompositeSpaceWeather, c.CurrentLevel,
            "Condição de clima espacial elevada para Alto",
            $"A condição composta subiu de {Label(c.PreviousLevel)} para {Label(c.CurrentLevel)}.",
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

    private static string Label(RiskLevel level) => level.Severity switch
    {
        0 => "Baixo",
        1 => "Moderado",
        2 => "Alto",
        _ => "Crítico",
    };

    private static string Describe(SolarEventKind kind) => kind switch
    {
        SolarEventKind.FLR => "Flare solar",
        SolarEventKind.CME => "CME",
        SolarEventKind.GST => "Tempestade geomagnética",
        _ => kind.ToString(),
    };
}
