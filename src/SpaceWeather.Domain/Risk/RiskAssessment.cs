using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Risk;

public sealed record RiskAssessment(RiskLevel Level, IReadOnlyList<string> Factors)
{
    public static RiskAssessment Nominal(string reason) => new(RiskLevel.Low, [reason]);
}

/// <summary>Tunable thresholds of the rule engine (bound from configuration "RiskPolicy").</summary>
public sealed record RiskPolicy
{
    public double NeoCloseApproachLunar { get; init; } = 1.0;
    public double NeoWatchApproachLunar { get; init; } = 5.0;
    public double NeoHighVelocityKmS { get; init; } = 15.0;
    public double NeoLargeDiameterMeters { get; init; } = 140.0;
    public double CmeFastSpeedKmS { get; init; } = 1000.0;
    public double CmeExtremeSpeedKmS { get; init; } = 2000.0;
    public int CompositeWindowHours { get; init; } = 72;

    public static RiskPolicy Default { get; } = new();
}
