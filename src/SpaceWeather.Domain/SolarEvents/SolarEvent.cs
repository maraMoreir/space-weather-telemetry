using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.SolarEvents;

public enum SolarEventKind
{
    CME,
    GST,
    FLR,
}

/// <summary>
/// Aggregate root for DONKI solar events. Each concrete kind (CME/GST/FLR) is a subtype stored in one table (TPH).
/// Identity for idempotency is (Kind, ExternalId); content changes are detected by <see cref="PayloadHash"/>.
/// C# 15 <c>closed</c>: only this assembly can derive from it, so switches over the subtypes are checked for exhaustiveness.
/// </summary>
public closed class SolarEvent : AggregateRoot
{
    protected SolarEvent() { }

    protected SolarEvent(SolarEventKind kind, string externalId, DateTime startTimeUtc, string payloadHash)
    {
        if (string.IsNullOrWhiteSpace(externalId)) throw new DomainException("External id is required.");
        Kind = kind;
        ExternalId = externalId;
        StartTimeUtc = DateTime.SpecifyKind(startTimeUtc, DateTimeKind.Utc);
        PayloadHash = payloadHash;
        FirstSeenAtUtc = LastUpdatedAtUtc = DateTime.UtcNow;
    }

    public SolarEventKind Kind { get; private set; }
    public string ExternalId { get; private set; } = string.Empty;
    public DateTime StartTimeUtc { get; protected set; }
    public string? SourceLocation { get; protected set; }
    public int? ActiveRegion { get; protected set; }
    public string? Link { get; protected set; }
    public List<string> LinkedEventIds { get; protected set; } = [];
    public string PayloadHash { get; private set; } = string.Empty;
    public int Revision { get; private set; } = 1;
    public RiskLevel Risk { get; private set; } = RiskLevel.Low;
    public List<string> RiskFactors { get; private set; } = [];
    public DateTime FirstSeenAtUtc { get; private set; }
    public DateTime LastUpdatedAtUtc { get; private set; }

    public bool HasSamePayload(string payloadHash) => string.Equals(PayloadHash, payloadHash, StringComparison.Ordinal);

    protected void SetCommon(string? sourceLocation, int? activeRegion, string? link, IEnumerable<string>? linkedEventIds)
    {
        SourceLocation = sourceLocation;
        ActiveRegion = activeRegion;
        Link = link;
        LinkedEventIds = linkedEventIds?.Distinct().ToList() ?? [];
    }

    protected void MarkRevised(string payloadHash)
    {
        PayloadHash = payloadHash;
        Revision++;
        LastUpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Applies a rule-engine assessment, raising domain events only on severity transitions.</summary>
    public void ApplyAssessment(RiskAssessment assessment)
    {
        RiskFactors = [.. assessment.Factors];
        if (assessment.Level == Risk) return;

        var previous = Risk;
        Risk = assessment.Level;
        Raise(new SolarEventRiskChanged(Id, ExternalId, Kind, previous, Risk, assessment.Factors, StartTimeUtc));

        if (Risk == RiskLevel.Critical && previous < RiskLevel.Critical)
            Raise(new CriticalSpaceWeatherDetected($"DONKI/{Kind}", ExternalId, previous, assessment.Factors, StartTimeUtc));
    }
}
