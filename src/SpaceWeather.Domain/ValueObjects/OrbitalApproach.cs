namespace SpaceWeather.Domain.ValueObjects;

/// <summary>A close approach of a NEO to Earth.</summary>
public sealed record OrbitalApproach
{
    public const double KmPerLunarDistance = 384_400d;

    public OrbitalApproach(DateTime approachTimeUtc, double missDistanceKm, double relativeVelocityKmS, bool isPotentiallyHazardous)
    {
        if (missDistanceKm < 0) throw new ArgumentOutOfRangeException(nameof(missDistanceKm));
        if (relativeVelocityKmS < 0) throw new ArgumentOutOfRangeException(nameof(relativeVelocityKmS));
        ApproachTimeUtc = DateTime.SpecifyKind(approachTimeUtc, DateTimeKind.Utc);
        MissDistanceKm = missDistanceKm;
        RelativeVelocityKmS = relativeVelocityKmS;
        IsPotentiallyHazardous = isPotentiallyHazardous;
    }

    // EF Core materialization
    private OrbitalApproach() { }

    public DateTime ApproachTimeUtc { get; private init; }
    public double MissDistanceKm { get; private init; }
    public double RelativeVelocityKmS { get; private init; }
    public bool IsPotentiallyHazardous { get; private init; }

    public double MissDistanceLunar => MissDistanceKm / KmPerLunarDistance;
}
