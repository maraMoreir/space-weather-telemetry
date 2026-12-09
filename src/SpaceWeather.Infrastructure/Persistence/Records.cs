namespace SpaceWeather.Infrastructure.Persistence;

/// <summary>Raw NASA payload, stored once per distinct content hash (audit + reprocessing).</summary>
public sealed class RawSnapshot
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Source { get; init; }
    public required string ExternalId { get; init; }
    public required string PayloadHash { get; init; }
    public required string PayloadJson { get; init; }
    public DateTime FetchedAtUtc { get; init; } = DateTime.UtcNow;
}

/// <summary>Ingestion progress per source (e.g. "DONKI/CME", "NeoWs/feed").</summary>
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

    public void MarkSuccess(DateOnly start, DateOnly end, int items)
    {
        LastWindowStartUtc = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        LastWindowEndUtc = end.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        LastSuccessAtUtc = LastAttemptAtUtc = DateTime.UtcNow;
        ConsecutiveFailures = 0;
        ItemsLastRun = items;
        LastError = null;
    }

    /// <summary>Cycle intentionally not executed (e.g. request budget exhausted): not counted as a failure.</summary>
    public void MarkSkipped(string reason)
    {
        LastAttemptAtUtc = DateTime.UtcNow;
        LastError = reason.Length > 500 ? reason[..500] : reason;
    }

    public void MarkFailure(string error)
    {
        LastAttemptAtUtc = DateTime.UtcNow;
        ConsecutiveFailures++;
        LastError = error.Length > 500 ? error[..500] : error;
    }
}

/// <summary>Transactional outbox row, written in the same SaveChanges as the state change.</summary>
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
