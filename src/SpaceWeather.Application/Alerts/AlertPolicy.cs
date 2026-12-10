using System.Globalization;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Application.Alerts;

/// <summary>
/// Decide quais eventos de domínio viram alertas para o operador. Eventos que não exigem atenção retornam <c>null</c>.
/// </summary>
public static class AlertPolicy
{
    public static SpaceWeatherAlert? ToAlert(IDomainEvent domainEvent) => domainEvent switch
    {
        CriticalSpaceWeatherDetected { Kind: null } composite => SpaceWeatherAlert.Raise(
            AlertCategory.CompositeSpaceWeather, RiskLevel.Critical,
            "Condições CRÍTICAS de clima espacial",
            "A atividade solar combinada indica impacto geomagnético/de rádio severo na Terra.",
            null, nameof(CriticalSpaceWeatherDetected), composite.Factors, composite.EventTimeUtc),

        CriticalSpaceWeatherDetected { Kind: { } kind } critical => SpaceWeatherAlert.Raise(
            CategoryFor(kind), RiskLevel.Critical,
            $"CRÍTICO: evento {kind} {critical.ExternalId}",
            $"O evento {critical.ExternalId} subiu de {Label(critical.PreviousLevel)} para {Label(RiskLevel.Critical)}.",
            critical.ExternalId, nameof(CriticalSpaceWeatherDetected), critical.Factors, critical.EventTimeUtc),

        HazardousApproachIdentified approach => SpaceWeatherAlert.Raise(
            AlertCategory.NearEarthObject, approach.Level,
            $"Aproximação perigosa: {approach.Name}",
            string.Create(CultureInfo.InvariantCulture,
                $"{approach.Name} passa a {approach.MissDistanceLunar:0.00} DL (distâncias lunares), {approach.RelativeVelocityKmS:0.0} km/s em {approach.ApproachTimeUtc:yyyy-MM-dd HH:mm}Z."),
            approach.ExternalId, nameof(HazardousApproachIdentified), approach.Factors, approach.ApproachTimeUtc),

        SolarEventRiskChanged riskChange when EscalatedToHigh(riskChange.PreviousLevel, riskChange.CurrentLevel) => SpaceWeatherAlert.Raise(
            CategoryFor(riskChange.Kind), riskChange.CurrentLevel,
            $"{Describe(riskChange.Kind)} {riskChange.ExternalId} classificado como {Label(RiskLevel.High)}",
            $"{Describe(riskChange.Kind)} {riskChange.ExternalId} subiu de {Label(riskChange.PreviousLevel)} para {Label(riskChange.CurrentLevel)}.",
            riskChange.ExternalId, nameof(SolarEventRiskChanged), riskChange.Factors, riskChange.EventTimeUtc),

        SpaceWeatherConditionChanged conditionChange when EscalatedToHigh(conditionChange.PreviousLevel, conditionChange.CurrentLevel) => SpaceWeatherAlert.Raise(
            AlertCategory.CompositeSpaceWeather, conditionChange.CurrentLevel,
            "Condição de clima espacial elevada para Alto",
            $"A condição composta subiu de {Label(conditionChange.PreviousLevel)} para {Label(conditionChange.CurrentLevel)}.",
            null, nameof(SpaceWeatherConditionChanged), conditionChange.Factors, conditionChange.OccurredAtUtc),

        _ => null,
    };

    private static bool EscalatedToHigh(RiskLevel previous, RiskLevel current) =>
        current == RiskLevel.High && current > previous;

    private static AlertCategory CategoryFor(SolarEventKind kind) => kind switch
    {
        SolarEventKind.FLR => AlertCategory.SolarFlare,
        SolarEventKind.CME => AlertCategory.CoronalMassEjection,
        SolarEventKind.GST => AlertCategory.GeomagneticStorm,
        _ => AlertCategory.CompositeSpaceWeather,
    };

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
