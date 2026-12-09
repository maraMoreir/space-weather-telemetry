using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Risk;

/// <summary>Singleton aggregate holding the current composite space-weather risk.</summary>
public sealed class SpaceWeatherCondition : AggregateRoot
{
    public static readonly Guid GlobalId = Guid.Parse("00000000-0000-0000-0000-00000000c0de");

    private SpaceWeatherCondition() { }

    public static SpaceWeatherCondition CreateGlobal() => new()
    {
        Id = GlobalId,
        Level = RiskLevel.Low,
        EvaluatedAtUtc = DateTime.UtcNow,
    };

    public RiskLevel Level { get; private set; }
    public List<string> Factors { get; private set; } = [];
    public DateTime EvaluatedAtUtc { get; private set; }

    public void Apply(RiskAssessment assessment)
    {
        Factors = [.. assessment.Factors];
        EvaluatedAtUtc = DateTime.UtcNow;
        if (assessment.Level == Level) return;

        var previous = Level;
        Level = assessment.Level;
        Raise(new SpaceWeatherConditionChanged(previous, Level, assessment.Factors));

        if (Level == RiskLevel.Critical && previous < RiskLevel.Critical)
            Raise(new CriticalSpaceWeatherDetected("Composite", null, previous, assessment.Factors, EvaluatedAtUtc));
    }
}
