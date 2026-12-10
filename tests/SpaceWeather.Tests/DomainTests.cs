using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.NearEarthObjects;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Tests;

public class ValueObjectTests
{
    [Theory]
    [InlineData("X8.7", 'X', 8.7, true)]
    [InlineData("M5.0", 'M', 5.0, true)]
    [InlineData("M4.9", 'M', 4.9, false)]
    [InlineData("c3.2", 'C', 3.2, false)]
    [InlineData("X", 'X', 1.0, true)]
    public void FlareClass_parses_and_classifies(string raw, char letter, double magnitude, bool strong)
    {
        var flareClass = FlareClass.Parse(raw);
        Assert.Equal(letter, flareClass.Letter);
        Assert.Equal(magnitude, flareClass.Magnitude, 3);
        Assert.Equal(strong, flareClass.IsStrong);
    }

    [Fact]
    public void FlareClass_flux_is_ordered_across_letters()
    {
        Assert.True(FlareClass.Parse("X1.0").PeakFluxWm2 > FlareClass.Parse("M9.9").PeakFluxWm2);
        Assert.Equal(1e-4, FlareClass.Parse("X1.0").PeakFluxWm2, 10);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Z1.0")]
    [InlineData("Xabc")]
    public void FlareClass_rejects_garbage(string raw) => Assert.False(FlareClass.TryParse(raw, out _));

    [Theory]
    [InlineData(4.67, 0)]
    [InlineData(5.0, 1)]
    [InlineData(7.67, 3)]
    [InlineData(9.0, 5)]
    public void KpIndex_maps_to_noaa_g_scale(double kp, int expectedGScale) => Assert.Equal(expectedGScale, new KpIndex(kp).GScale);

    [Fact]
    public void KpIndex_rejects_out_of_range() => Assert.Throws<ArgumentOutOfRangeException>(() => new KpIndex(9.5));

    [Fact]
    public void RiskLevel_is_ordered_and_parsable()
    {
        Assert.True(RiskLevel.Critical > RiskLevel.High);
        Assert.Equal(RiskLevel.High, RiskLevel.Max(RiskLevel.Moderate, RiskLevel.High));
        Assert.Equal(RiskLevel.Moderate, RiskLevel.Parse("moderate"));
        Assert.Equal(RiskLevel.Critical, RiskLevel.Low.Escalate(5));
    }

    [Fact]
    public void OrbitalApproach_converts_to_lunar_distances() =>
        Assert.Equal(2.0, new OrbitalApproach(DateTime.UtcNow, 768_800, 10, false).MissDistanceLunar, 6);
}

public class RiskEngineTests
{
    private readonly SpaceWeatherRiskEngine _engine = new(RiskPolicy.Default);

    internal static SolarFlare Flare(string flareClass, DateTime? startTimeUtc = null) => SolarFlare.Create(
        new SolarFlareData($"FLR-{flareClass}-{Guid.NewGuid():N}", startTimeUtc ?? DateTime.UtcNow.AddHours(-5), null, null, FlareClass.Parse(flareClass), "S10W10", 14000, null, []), "h");

    internal static CoronalMassEjection Cme(double speed, bool isEarthDirected, double? kp = null, DateTime? startTimeUtc = null) => CoronalMassEjection.Create(
        new CmeData($"CME-{Guid.NewGuid():N}", startTimeUtc ?? DateTime.UtcNow.AddHours(-4), speed, 40, 0, 0, "O", isEarthDirected,
            isEarthDirected ? DateTime.UtcNow.AddHours(20) : null, kp is { } predictedKp ? new KpIndex(predictedKp) : null, null, null, null, null, []), "h");

    internal static GeomagneticStorm Storm(double kp, DateTime? startTimeUtc = null) => GeomagneticStorm.Create(
        new GeomagneticStormData($"GST-{Guid.NewGuid():N}", startTimeUtc ?? DateTime.UtcNow.AddHours(-2), [new KpReading(DateTime.UtcNow.AddHours(-2), kp, "NOAA")], null, []), "h");

    internal static NearEarthObject Neo(double missDistanceLunar, double velocityKmS, bool isHazardous, double maxDiameterMeters = 50) => NearEarthObject.Create(
        new NearEarthObjectData("3000001", "(2026 TEST)", null, 22, maxDiameterMeters / 2, maxDiameterMeters, isHazardous, false,
            new OrbitalApproach(DateTime.UtcNow.AddDays(1), missDistanceLunar * OrbitalApproach.KmPerLunarDistance, velocityKmS, isHazardous)), "h");

    [Theory]
    [InlineData("C5.0", "Low")]
    [InlineData("M2.0", "Low")]
    [InlineData("M6.1", "Moderate")]
    [InlineData("X1.1", "High")]
    [InlineData("X12", "Critical")]
    public void Flare_rules(string flareClass, string expected) => Assert.Equal(expected, _engine.Assess(Flare(flareClass)).Level.Name);

    [Theory]
    [InlineData(2500, false, null, "Moderate")]
    [InlineData(600, false, null, "Low")]
    [InlineData(600, true, null, "Moderate")]
    [InlineData(1200, true, null, "High")]
    [InlineData(900, true, 8.0, "Critical")]
    [InlineData(2100, true, null, "Critical")]
    public void Cme_rules(double speed, bool isEarthDirected, double? kp, string expected) =>
        Assert.Equal(expected, _engine.Assess(Cme(speed, isEarthDirected, kp)).Level.Name);

    [Theory]
    [InlineData(4.0, "Low")]
    [InlineData(5.33, "Moderate")]
    [InlineData(6.67, "High")]
    [InlineData(8.33, "Critical")]
    public void Storm_rules(double kp, string expected) => Assert.Equal(expected, _engine.Assess(Storm(kp)).Level.Name);

    [Theory]
    [InlineData(0.4, 18, true, "Critical")]
    [InlineData(0.4, 18, false, "High")]
    [InlineData(0.4, 8, true, "High")]
    [InlineData(0.8, 8, false, "Moderate")]
    [InlineData(3.0, 8, true, "Moderate")]
    [InlineData(30, 25, true, "Low")]
    public void Neo_rules(double missDistanceLunar, double velocityKmS, bool isHazardous, string expected) =>
        Assert.Equal(expected, _engine.Assess(Neo(missDistanceLunar, velocityKmS, isHazardous)).Level.Name);

    [Fact]
    public void Composite_strong_flare_plus_earth_cme_plus_high_kp_is_critical()
    {
        SolarEvent[] events = [Flare("X2.0"), Cme(1300, isEarthDirected: true), Storm(7.33)];
        var result = _engine.AssessSituation(events);
        Assert.Equal(RiskLevel.Critical, result.Level);
        Assert.Contains(result.Factors, factor => factor.StartsWith("REGRA: flare forte + CME direcionada à Terra"));
    }

    [Fact]
    public void Composite_strong_flare_plus_earth_cme_without_storm_is_high()
    {
        SolarEvent[] events = [Flare("M7.0"), Cme(900, isEarthDirected: true)];
        Assert.Equal(RiskLevel.High, _engine.AssessSituation(events).Level);
    }

    [Fact]
    public void Composite_single_critical_flare_alone_is_capped_at_high()
    {
        var flare = Flare("X15");
        flare.ApplyAssessment(_engine.Assess(flare));
        Assert.Equal(RiskLevel.High, _engine.AssessSituation([flare]).Level);
    }

    [Fact]
    public void Composite_quiet_sun_is_low() => Assert.Equal(RiskLevel.Low, _engine.AssessSituation([]).Level);
}

public class AggregateEventTests
{
    private readonly SpaceWeatherRiskEngine _engine = new(RiskPolicy.Default);

    [Fact]
    public void Escalation_to_critical_raises_CriticalSpaceWeatherDetected_once()
    {
        var cme = RiskEngineTests.Cme(2200, isEarthDirected: true);
        cme.ApplyAssessment(_engine.Assess(cme));
        Assert.Contains(cme.DomainEvents, domainEvent => domainEvent is CriticalSpaceWeatherDetected);
        cme.ClearDomainEvents();

        cme.ApplyAssessment(_engine.Assess(cme));
        Assert.Empty(cme.DomainEvents);
    }

    [Fact]
    public void Hazardous_approach_raised_only_on_upward_transition_to_high_or_more()
    {
        var neo = RiskEngineTests.Neo(0.3, 20, isHazardous: true);
        neo.ApplyAssessment(_engine.Assess(neo));
        var evt = Assert.Single(neo.DomainEvents.OfType<HazardousApproachIdentified>());
        Assert.Equal(RiskLevel.Critical, evt.Level);

        neo.ClearDomainEvents();
        neo.ApplyAssessment(new RiskAssessment(RiskLevel.High, ["downgrade"]));
        Assert.Empty(neo.DomainEvents.OfType<HazardousApproachIdentified>());
    }

    [Fact]
    public void Condition_raises_change_and_critical_events()
    {
        var condition = SpaceWeatherCondition.CreateGlobal();
        condition.Apply(new RiskAssessment(RiskLevel.Critical, ["fator"]));
        Assert.Contains(condition.DomainEvents, domainEvent => domainEvent is SpaceWeatherConditionChanged);
        Assert.Contains(condition.DomainEvents, domainEvent => domainEvent is CriticalSpaceWeatherDetected { Kind: null });
    }

    [Fact]
    public void Alert_acknowledge_is_idempotent()
    {
        var alert = SpaceWeather.Domain.Alerts.SpaceWeatherAlert.Raise(
            SpaceWeather.Domain.Alerts.AlertCategory.SolarFlare, RiskLevel.High, "t", "m", "id", "test", [], DateTime.UtcNow);
        alert.ClearDomainEvents();
        alert.Acknowledge("ops");
        alert.Acknowledge("someone-else");
        Assert.Equal("ops", alert.AcknowledgedBy);
        Assert.Single(alert.DomainEvents.OfType<SpaceWeatherAlertAcknowledged>());
    }
}
