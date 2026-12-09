using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.SolarEvents;

public sealed record SolarFlareData(
    string FlareId,
    DateTime BeginTimeUtc,
    DateTime? PeakTimeUtc,
    DateTime? EndTimeUtc,
    FlareClass FlareClass,
    string? SourceLocation,
    int? ActiveRegion,
    string? Link,
    IReadOnlyList<string> LinkedEventIds);

public sealed class SolarFlare : SolarEvent
{
    private SolarFlare() { }

    private SolarFlare(SolarFlareData data, string payloadHash)
        : base(SolarEventKind.FLR, data.FlareId, data.BeginTimeUtc, payloadHash) => Map(data);

    public FlareClass FlareClass { get; private set; }
    public DateTime? PeakTimeUtc { get; private set; }
    public DateTime? EndTimeUtc { get; private set; }

    public static SolarFlare Create(SolarFlareData data, string payloadHash) => new(data, payloadHash);

    public void Revise(SolarFlareData data, string payloadHash)
    {
        Map(data);
        MarkRevised(payloadHash);
    }

    private void Map(SolarFlareData data)
    {
        StartTimeUtc = data.BeginTimeUtc;
        FlareClass = data.FlareClass;
        PeakTimeUtc = data.PeakTimeUtc;
        EndTimeUtc = data.EndTimeUtc;
        SetCommon(data.SourceLocation, data.ActiveRegion, data.Link, data.LinkedEventIds);
    }
}
