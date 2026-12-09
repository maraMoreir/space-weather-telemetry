using SpaceWeather.Domain.Common;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.NearEarthObjects;

public sealed record NearEarthObjectData(
    string NeoReferenceId,
    string Name,
    string? NasaJplUrl,
    double? AbsoluteMagnitudeH,
    double? EstimatedDiameterMinMeters,
    double? EstimatedDiameterMaxMeters,
    bool IsPotentiallyHazardous,
    bool IsSentryObject,
    OrbitalApproach Approach);

/// <summary>Aggregate for a NEO and its next close approach to Earth (NeoWs).</summary>
public sealed class NearEarthObject : AggregateRoot
{
    private NearEarthObject() { }

    private NearEarthObject(NearEarthObjectData data, string payloadHash)
    {
        ExternalId = data.NeoReferenceId;
        FirstSeenAtUtc = LastUpdatedAtUtc = DateTime.UtcNow;
        PayloadHash = payloadHash;
        Map(data);
    }

    public string ExternalId { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? NasaJplUrl { get; private set; }
    public double? AbsoluteMagnitudeH { get; private set; }
    public double? EstimatedDiameterMinMeters { get; private set; }
    public double? EstimatedDiameterMaxMeters { get; private set; }
    public bool IsPotentiallyHazardous { get; private set; }
    public bool IsSentryObject { get; private set; }
    public string? OrbitClass { get; private set; }
    public OrbitalApproach Approach { get; private set; } = null!;
    public string PayloadHash { get; private set; } = string.Empty;
    public int Revision { get; private set; } = 1;
    public RiskLevel Risk { get; private set; } = RiskLevel.Low;
    public List<string> RiskFactors { get; private set; } = [];
    public DateTime FirstSeenAtUtc { get; private set; }
    public DateTime LastUpdatedAtUtc { get; private set; }

    public double? EstimatedDiameterMeanMeters =>
        EstimatedDiameterMinMeters is { } min && EstimatedDiameterMaxMeters is { } max ? (min + max) / 2 : null;

    public static NearEarthObject Create(NearEarthObjectData data, string payloadHash) => new(data, payloadHash);

    public bool HasSamePayload(string payloadHash) => string.Equals(PayloadHash, payloadHash, StringComparison.Ordinal);

    public void Revise(NearEarthObjectData data, string payloadHash)
    {
        Map(data);
        PayloadHash = payloadHash;
        Revision++;
        LastUpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Enrichment from the NeoWs lookup endpoint.</summary>
    public void EnrichOrbit(string? orbitClass)
    {
        OrbitClass = orbitClass;
        LastUpdatedAtUtc = DateTime.UtcNow;
    }

    public void ApplyAssessment(RiskAssessment assessment)
    {
        RiskFactors = [.. assessment.Factors];
        if (assessment.Level == Risk) return;

        var previous = Risk;
        Risk = assessment.Level;

        if (Risk >= RiskLevel.High && Risk > previous)
        {
            Raise(new HazardousApproachIdentified(
                Id, ExternalId, Name, Risk, previous,
                Approach.MissDistanceLunar, Approach.RelativeVelocityKmS, Approach.ApproachTimeUtc,
                assessment.Factors));
        }
    }

    private void Map(NearEarthObjectData data)
    {
        Name = data.Name;
        NasaJplUrl = data.NasaJplUrl;
        AbsoluteMagnitudeH = data.AbsoluteMagnitudeH;
        EstimatedDiameterMinMeters = data.EstimatedDiameterMinMeters;
        EstimatedDiameterMaxMeters = data.EstimatedDiameterMaxMeters;
        IsPotentiallyHazardous = data.IsPotentiallyHazardous;
        IsSentryObject = data.IsSentryObject;
        Approach = data.Approach;
    }
}
