using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.SolarEvents;

public sealed record KpReading(DateTime ObservedAtUtc, double Kp, string? Source);

public sealed record GeomagneticStormData(
    string GstId,
    DateTime StartTimeUtc,
    IReadOnlyList<KpReading> KpReadings,
    string? Link,
    IReadOnlyList<string> LinkedEventIds);

public sealed class GeomagneticStorm : SolarEvent
{
    private GeomagneticStorm() { }

    private GeomagneticStorm(GeomagneticStormData data, string payloadHash)
        : base(SolarEventKind.GST, data.GstId, data.StartTimeUtc, payloadHash) => Map(data);

    public List<KpReading> KpReadings { get; private set; } = [];
    public KpIndex MaxKp { get; private set; }

    public static GeomagneticStorm Create(GeomagneticStormData data, string payloadHash) => new(data, payloadHash);

    public void Revise(GeomagneticStormData data, string payloadHash)
    {
        Map(data);
        MarkRevised(payloadHash);
    }

    private void Map(GeomagneticStormData data)
    {
        StartTimeUtc = data.StartTimeUtc;
        KpReadings = [.. data.KpReadings.OrderBy(reading => reading.ObservedAtUtc)];
        MaxKp = new KpIndex(KpReadings.Count == 0 ? 0 : Math.Clamp(KpReadings.Max(reading => reading.Kp), 0, 9));
        SetCommon(null, null, data.Link, data.LinkedEventIds);
    }
}
