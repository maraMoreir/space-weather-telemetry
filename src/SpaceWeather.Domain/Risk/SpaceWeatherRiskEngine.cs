using System.Globalization;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Risk;

/// <summary>
/// Pure domain service: evaluates individual events and the combined situation.
/// No I/O; thresholds come from <see cref="RiskPolicy"/>.
/// </summary>
public sealed class SpaceWeatherRiskEngine(RiskPolicy policy)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public RiskPolicy Policy { get; } = policy;

    public RiskAssessment Assess(SolarEvent solarEvent) => solarEvent switch
    {
        SolarFlare flare => AssessFlare(flare.FlareClass),
        CoronalMassEjection cme => AssessCme(cme),
        GeomagneticStorm gst => AssessKp(gst.MaxKp),
        _ => RiskAssessment.Nominal("Unknown event type"),
    };

    public RiskAssessment AssessFlare(FlareClass fc)
    {
        var f = $"Flare {fc} (peak flux {fc.PeakFluxWm2.ToString("0.0e0", Inv)} W/m²)";
        return fc switch
        {
            { IsX: true, Magnitude: >= 10 } => new(RiskLevel.Critical, [f, "X10+ — R4/R5 extreme radio blackout"]),
            { IsX: true } => new(RiskLevel.High, [f, "X-class — R3 strong radio blackout"]),
            { IsM: true, Magnitude: >= 5 } => new(RiskLevel.Moderate, [f, "Strong M-class — R2 radio blackout"]),
            { IsM: true } => new(RiskLevel.Low, [f, "M-class — R1 minor radio blackout"]),
            _ => new(RiskLevel.Low, [f]),
        };
    }

    public RiskAssessment AssessCme(CoronalMassEjection cme)
    {
        var factors = new List<string>();
        var speed = cme.SpeedKmS ?? 0;
        if (cme.SpeedKmS is not null) factors.Add($"CME speed {speed:0} km/s");

        if (!cme.IsEarthDirected)
        {
            factors.Add("Not Earth-directed (no WSA-ENLIL Earth impact)");
            return new(speed >= Policy.CmeExtremeSpeedKmS ? RiskLevel.Moderate : RiskLevel.Low, factors);
        }

        factors.Add("Earth-directed CME");
        if (cme.EstimatedShockArrivalUtc is { } eta) factors.Add($"Shock ETA {eta:yyyy-MM-dd HH:mm}Z");
        if (cme.PredictedKp is { } kp) factors.Add($"Predicted Kp {kp}");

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
            >= 4 => new(RiskLevel.Critical, [f, "Severe/extreme geomagnetic storm"]),
            >= 2 => new(RiskLevel.High, [f, "Moderate/strong geomagnetic storm"]),
            1 => new(RiskLevel.Moderate, [f, "Minor geomagnetic storm"]),
            _ => new(RiskLevel.Low, [f]),
        };
    }

    public RiskAssessment Assess(NearEarthObject neo)
    {
        var a = neo.Approach;
        var ld = a.MissDistanceLunar;
        var factors = new List<string>
        {
            $"Miss distance {ld.ToString("0.00", Inv)} LD ({a.MissDistanceKm:N0} km)",
            $"Relative velocity {a.RelativeVelocityKmS.ToString("0.0", Inv)} km/s",
        };
        if (neo.IsPotentiallyHazardous) factors.Add("Flagged potentially hazardous (PHA)");
        if (neo.IsSentryObject) factors.Add("Sentry impact-monitoring object");

        var close = ld <= Policy.NeoCloseApproachLunar;
        var watch = ld <= Policy.NeoWatchApproachLunar;
        var fast = a.RelativeVelocityKmS >= Policy.NeoHighVelocityKmS;
        var large = neo.EstimatedDiameterMaxMeters >= Policy.NeoLargeDiameterMeters;
        if (large) factors.Add($"Diameter up to {neo.EstimatedDiameterMaxMeters:0} m");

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

    /// <summary>
    /// Composite rules over a recent window: e.g. strong flare + Earth-directed CME + elevated Kp ⇒ Critical.
    /// </summary>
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
        if (strongestFlare is not null) factors.Add($"Strongest flare: {strongestFlare.FlareClass}");
        if (earthCme) factors.Add($"{earthCmes.Count} Earth-directed CME(s), fastest {earthCmes.Max(c => c.SpeedKmS ?? 0):0} km/s");
        if (storms.Count > 0) factors.Add($"Max observed Kp {maxObservedKp} (G{maxObservedKp.GScale})");
        if (maxPredictedKp > 0) factors.Add($"Max predicted Kp {maxPredictedKp.ToString("0.#", Inv)}");

        RiskLevel level;
        if (strongFlare && earthCme && kpElevated)
        {
            level = RiskLevel.Critical;
            factors.Add("RULE: strong flare + Earth-directed CME + elevated Kp");
        }
        else if (maxObservedKp.GScale >= 4)
        {
            level = RiskLevel.Critical;
            factors.Add("RULE: G4+ storm in progress");
        }
        else if (strongFlare && earthCme)
        {
            level = RiskLevel.High;
            factors.Add("RULE: strong flare with Earth-directed CME (storm likely)");
        }
        else
        {
            // Fall back to the worst individual assessment, but a single non-storm event never makes the composite Critical.
            var worst = recentEvents.Select(e => e.Risk).DefaultIfEmpty(RiskLevel.Low).Max();
            level = worst == RiskLevel.Critical && maxObservedKp.GScale < 4 ? RiskLevel.High : worst;
        }

        if (factors.Count == 0) factors.Add($"Quiet: no significant activity in last {Policy.CompositeWindowHours}h");
        return new(level, factors);
    }
}
