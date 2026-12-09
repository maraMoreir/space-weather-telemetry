namespace SpaceWeather.Application.Contracts;

public sealed record SolarEventDto(
    Guid Id,
    string Kind,
    string ExternalId,
    DateTime StartTimeUtc,
    string Risk,
    IReadOnlyList<string> RiskFactors,
    string Summary,
    string? FlareClass,
    DateTime? PeakTimeUtc,
    double? SpeedKmS,
    bool? IsEarthDirected,
    DateTime? EstimatedShockArrivalUtc,
    double? PredictedKp,
    double? MaxKp,
    string? SourceLocation,
    int? ActiveRegion,
    string? Link,
    int Revision,
    DateTime LastUpdatedAtUtc);

public sealed record NeoDto(
    Guid Id,
    string ExternalId,
    string Name,
    string Risk,
    IReadOnlyList<string> RiskFactors,
    bool IsPotentiallyHazardous,
    bool IsSentryObject,
    double? EstimatedDiameterMinMeters,
    double? EstimatedDiameterMaxMeters,
    DateTime ApproachTimeUtc,
    double MissDistanceKm,
    double MissDistanceLunar,
    double RelativeVelocityKmS,
    string? OrbitClass,
    string? NasaJplUrl,
    int Revision,
    DateTime LastUpdatedAtUtc);

public sealed record AlertDto(
    Guid Id,
    string Category,
    string Level,
    string Title,
    string Message,
    string? SourceExternalId,
    string TriggeredBy,
    IReadOnlyList<string> Factors,
    DateTime EventTimeUtc,
    DateTime RaisedAtUtc,
    DateTime? AcknowledgedAtUtc,
    string? AcknowledgedBy);

public sealed record ConditionDto(string Level, IReadOnlyList<string> Factors, DateTime EvaluatedAtUtc);

public sealed record CheckpointDto(
    string Source,
    DateTime? LastWindowStartUtc,
    DateTime? LastWindowEndUtc,
    DateTime? LastSuccessAtUtc,
    DateTime? LastAttemptAtUtc,
    int ConsecutiveFailures,
    int ItemsLastRun,
    string? LastError);

public sealed record LatestByCategoryDto(
    IReadOnlyList<SolarEventDto> Cme,
    IReadOnlyList<SolarEventDto> Gst,
    IReadOnlyList<SolarEventDto> Flr,
    IReadOnlyList<NeoDto> Neo);

public sealed record OverviewCountsDto(
    int OpenAlerts,
    int OpenCriticalAlerts,
    int SolarEventsLast7Days,
    int HazardousNeosUpcoming);

public sealed record TelemetryOverviewDto(
    ConditionDto Condition,
    LatestByCategoryDto Latest,
    OverviewCountsDto Counts,
    IReadOnlyList<CheckpointDto> Ingestion,
    DateTime GeneratedAtUtc);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);
