namespace SpaceWeather.Infrastructure.Persistence;

public sealed class RawSnapshot
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Source { get; init; }
    public required string ExternalId { get; init; }
    public required string PayloadHash { get; init; }
    public required string PayloadJson { get; init; }
    public DateTime FetchedAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed class IngestionCheckpoint
{
    public required string Source { get; init; }
    public DateTime? LastWindowStartUtc { get; set; }
    public DateTime? LastWindowEndUtc { get; set; }
    public DateTime? LastSuccessAtUtc { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public int ConsecutiveFailures { get; set; }
    public int ItemsLastRun { get; set; }
    public string? LastError { get; set; }

    internal const int MaxErrorLength = 500;

    internal static string Truncate(string text) => text.Length > MaxErrorLength ? text[..MaxErrorLength] : text;

    public void MarkSuccess(DateOnly start, DateOnly end, int items)
    {
        LastWindowStartUtc = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        LastWindowEndUtc = end.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        LastSuccessAtUtc = LastAttemptAtUtc = DateTime.UtcNow;
        ConsecutiveFailures = 0;
        ItemsLastRun = items;
        LastError = null;
    }

    public void MarkSkipped(string reason)
    {
        LastAttemptAtUtc = DateTime.UtcNow;
        LastError = Truncate(reason);
    }

    public void MarkFailure(string error)
    {
        LastAttemptAtUtc = DateTime.UtcNow;
        ConsecutiveFailures++;
        LastError = Truncate(error);
    }
}

public sealed class OutboxMessage
{
    public Guid Id { get; init; }
    public required string Type { get; init; }
    public required string Payload { get; init; }
    public DateTime OccurredAtUtc { get; init; }
    public DateTime? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}
