using SpaceWeather.Domain.ValueObjects;

namespace SpaceWeather.Domain.SolarEvents;

public sealed record CmeData(
    string ActivityId,
    DateTime StartTimeUtc,
    double? SpeedKmS,
    double? HalfAngleDeg,
    double? Latitude,
    double? Longitude,
    string? AnalysisType,
    bool IsEarthDirected,
    DateTime? EstimatedShockArrivalUtc,
    KpIndex? PredictedKp,
    string? Note,
    string? SourceLocation,
    int? ActiveRegion,
    string? Link,
    IReadOnlyList<string> LinkedEventIds);

public sealed class CoronalMassEjection : SolarEvent
{
    private const int MaxNoteLength = 1000;

    private CoronalMassEjection() { }

    private CoronalMassEjection(CmeData data, string payloadHash)
        : base(SolarEventKind.CME, data.ActivityId, data.StartTimeUtc, payloadHash) => Map(data);

    public double? SpeedKmS { get; private set; }
    public double? HalfAngleDeg { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public string? AnalysisType { get; private set; }
    public bool IsEarthDirected { get; private set; }
    public DateTime? EstimatedShockArrivalUtc { get; private set; }
    public KpIndex? PredictedKp { get; private set; }
    public string? Note { get; private set; }

    public static CoronalMassEjection Create(CmeData data, string payloadHash) => new(data, payloadHash);

    public void Revise(CmeData data, string payloadHash)
    {
        Map(data);
        MarkRevised(payloadHash);
    }

    private void Map(CmeData data)
    {
        StartTimeUtc = data.StartTimeUtc;
        SpeedKmS = data.SpeedKmS;
        HalfAngleDeg = data.HalfAngleDeg;
        Latitude = data.Latitude;
        Longitude = data.Longitude;
        AnalysisType = data.AnalysisType;
        IsEarthDirected = data.IsEarthDirected;
        EstimatedShockArrivalUtc = data.EstimatedShockArrivalUtc;
        PredictedKp = data.PredictedKp;
        Note = data.Note is { Length: > MaxNoteLength } note ? note[..MaxNoteLength] : data.Note;
        SetCommon(data.SourceLocation, data.ActiveRegion, data.Link, data.LinkedEventIds);
    }
}
