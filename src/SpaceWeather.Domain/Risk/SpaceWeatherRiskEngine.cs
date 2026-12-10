using System.Globalization;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Risk;

public sealed class SpaceWeatherRiskEngine(RiskPolicy policy)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public RiskPolicy Policy { get; } = policy;

    public RiskAssessment Assess(SolarEvent solarEvent) => solarEvent switch
    {
        SolarFlare flare => AssessFlare(flare.FlareClass),
        CoronalMassEjection cme => AssessCme(cme),
        GeomagneticStorm gst => AssessKp(gst.MaxKp),
    };

    public RiskAssessment AssessFlare(FlareClass fc)
    {
        var f = $"Flare {fc} (fluxo de pico {fc.PeakFluxWm2.ToString("0.0e0", Inv)} W/m²)";
        return fc switch
        {
            { IsX: true, Magnitude: >= 10 } => new(RiskLevel.Critical, [f, "X10+ — R4/R5 apagão de rádio extremo"]),
            { IsX: true } => new(RiskLevel.High, [f, "Classe X — R3 apagão de rádio forte"]),
            { IsM: true, Magnitude: >= 5 } => new(RiskLevel.Moderate, [f, "Classe M forte — R2 apagão de rádio"]),
            { IsM: true } => new(RiskLevel.Low, [f, "Classe M — R1 apagão de rádio menor"]),
            _ => new(RiskLevel.Low, [f]),
        };
    }

    public RiskAssessment AssessCme(CoronalMassEjection cme)
    {
        var factors = new List<string>();
        var speed = cme.SpeedKmS ?? 0;
        if (cme.SpeedKmS is not null) factors.Add($"Velocidade da CME {speed:0} km/s");

        if (!cme.IsEarthDirected)
        {
            factors.Add("Não direcionada à Terra (sem impacto previsto pelo WSA-ENLIL)");
            return new(speed >= Policy.CmeExtremeSpeedKmS ? RiskLevel.Moderate : RiskLevel.Low, factors);
        }

        factors.Add("CME direcionada à Terra");
        if (cme.EstimatedShockArrivalUtc is { } eta) factors.Add($"Chegada prevista do choque {eta:yyyy-MM-dd HH:mm}Z");
        if (cme.PredictedKp is { } kp) factors.Add($"Kp previsto {kp}");

        var level = RiskLevel.Moderate;
        if (speed >= Policy.CmeFastSpeedKmS || cme.PredictedKp is { Value: >= 6 }) level = RiskLevel.High;
        if (speed >= Policy.CmeExtremeSpeedKmS || cme.PredictedKp is { Value: >= 8 }) level = RiskLevel.Critical;
        return new(level, factors);
    }

    public RiskAssessment AssessKp(KpIndex kp)
    {
        var f = $"Kp {kp} (G{kp.GScale})";
        return kp.GScale switch
        {
            >= 4 => new(RiskLevel.Critical, [f, "Tempestade geomagnética severa/extrema"]),
            >= 2 => new(RiskLevel.High, [f, "Tempestade geomagnética moderada/forte"]),
            1 => new(RiskLevel.Moderate, [f, "Tempestade geomagnética menor"]),
            _ => new(RiskLevel.Low, [f]),
        };
    }

    public RiskAssessment Assess(NearEarthObject neo)
    {
        var a = neo.Approach;
        var ld = a.MissDistanceLunar;
        var factors = new List<string>
        {
            $"Distância de passagem {ld.ToString("0.00", Inv)} LD ({a.MissDistanceKm:N0} km)",
            $"Velocidade relativa {a.RelativeVelocityKmS.ToString("0.0", Inv)} km/s",
        };
        if (neo.IsPotentiallyHazardous) factors.Add("Classificado como potencialmente perigoso (PHA)");
        if (neo.IsSentryObject) factors.Add("Objeto monitorado pelo Sentry (risco de impacto)");

        var close = ld <= Policy.NeoCloseApproachLunar;
        var watch = ld <= Policy.NeoWatchApproachLunar;
        var fast = a.RelativeVelocityKmS >= Policy.NeoHighVelocityKmS;
        var large = neo.EstimatedDiameterMaxMeters >= Policy.NeoLargeDiameterMeters;
        if (large) factors.Add($"Diâmetro de até {neo.EstimatedDiameterMaxMeters:0} m");

        var level = (close, fast, neo.IsPotentiallyHazardous || neo.IsSentryObject, large) switch
        {
            (true, true, true, _) => RiskLevel.Critical,
            (true, true, _, _) or (true, _, true, _) or (true, _, _, true) => RiskLevel.High,
            (true, _, _, _) => RiskLevel.Moderate,
            _ when watch && (neo.IsPotentiallyHazardous || large) => RiskLevel.Moderate,
            _ => RiskLevel.Low,
        };
        return new(level, factors);
    }

    public RiskAssessment AssessSituation(IReadOnlyCollection<SolarEvent> recentEvents)
    {
        var flares = recentEvents.OfType<SolarFlare>().ToList();
        var cmes = recentEvents.OfType<CoronalMassEjection>().ToList();
        var storms = recentEvents.OfType<GeomagneticStorm>().ToList();

        var strongestFlare = flares.OrderByDescending(f => f.FlareClass.PeakFluxWm2).FirstOrDefault();
        var earthCmes = cmes.Where(c => c.IsEarthDirected).ToList();
        var maxObservedKp = storms.Count == 0 ? new KpIndex(0) : storms.Select(s => s.MaxKp).Max();
        var maxPredictedKp = earthCmes.Select(c => c.PredictedKp?.Value ?? 0).DefaultIfEmpty(0).Max();

        var strongFlare = strongestFlare?.FlareClass.IsStrong == true;
        var earthCme = earthCmes.Count > 0;
        var kpElevated = maxObservedKp.Value >= 7 || maxPredictedKp >= 7;

        var factors = new List<string>();
        if (strongestFlare is not null) factors.Add($"Flare mais forte: {strongestFlare.FlareClass}");
        if (earthCme) factors.Add($"{earthCmes.Count} CME(s) direcionada(s) à Terra, mais rápida a {earthCmes.Max(c => c.SpeedKmS ?? 0):0} km/s");
        if (storms.Count > 0) factors.Add($"Kp máximo observado {maxObservedKp} (G{maxObservedKp.GScale})");
        if (maxPredictedKp > 0) factors.Add($"Kp máximo previsto {maxPredictedKp.ToString("0.#", Inv)}");

        RiskLevel level;
        if (strongFlare && earthCme && kpElevated)
        {
            level = RiskLevel.Critical;
            factors.Add("REGRA: flare forte + CME direcionada à Terra + Kp elevado");
        }
        else if (maxObservedKp.GScale >= 4)
        {
            level = RiskLevel.Critical;
            factors.Add("REGRA: tempestade G4+ em andamento");
        }
        else if (strongFlare && earthCme)
        {
            level = RiskLevel.High;
            factors.Add("REGRA: flare forte com CME direcionada à Terra (tempestade provável)");
        }
        else
        {
            var worst = recentEvents.Select(e => e.Risk).DefaultIfEmpty(RiskLevel.Low).Max();
            level = worst == RiskLevel.Critical && maxObservedKp.GScale < 4 ? RiskLevel.High : worst;
        }

        if (factors.Count == 0) factors.Add($"Calmo: nenhuma atividade significativa nas últimas {Policy.CompositeWindowHours}h");
        return new(level, factors);
    }
}
