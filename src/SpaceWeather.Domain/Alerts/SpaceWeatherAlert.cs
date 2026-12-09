using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.Alerts;

public enum AlertCategory
{
    SolarFlare,
    CoronalMassEjection,
    GeomagneticStorm,
    CompositeSpaceWeather,
    NearEarthObject,
}

public sealed class SpaceWeatherAlert : AggregateRoot
{
    private SpaceWeatherAlert() { }

    public AlertCategory Category { get; private set; }
    public RiskLevel Level { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public string? SourceExternalId { get; private set; }
    public string TriggeredBy { get; private set; } = string.Empty;
    public List<string> Factors { get; private set; } = [];
    public DateTime EventTimeUtc { get; private set; }
    public DateTime RaisedAtUtc { get; private set; }
    public DateTime? AcknowledgedAtUtc { get; private set; }
    public string? AcknowledgedBy { get; private set; }

    public bool IsAcknowledged => AcknowledgedAtUtc is not null;

    public static SpaceWeatherAlert Raise(
        AlertCategory category,
        RiskLevel level,
        string title,
        string message,
        string? sourceExternalId,
        string triggeredBy,
        IEnumerable<string> factors,
        DateTime eventTimeUtc)
    {
        var alert = new SpaceWeatherAlert
        {
            Category = category,
            Level = level,
            Title = title,
            Message = message,
            SourceExternalId = sourceExternalId,
            TriggeredBy = triggeredBy,
            Factors = [.. factors],
            EventTimeUtc = DateTime.SpecifyKind(eventTimeUtc, DateTimeKind.Utc),
            RaisedAtUtc = DateTime.UtcNow,
        };
        alert.Raise(new SpaceWeatherAlertRaised(alert.Id, level));
        return alert;
    }

    public void Acknowledge(string by)
    {
        if (IsAcknowledged) return; // idempotent
        AcknowledgedAtUtc = DateTime.UtcNow;
        AcknowledgedBy = string.IsNullOrWhiteSpace(by) ? "operator" : by.Trim();
        Raise(new SpaceWeatherAlertAcknowledged(Id, AcknowledgedBy));
    }
}
