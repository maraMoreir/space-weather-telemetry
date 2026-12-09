namespace SpaceWeather.Infrastructure.Ingestion;

public sealed record Created(string ExternalId);
public sealed record Revised(string ExternalId, int Revision);
public sealed record Unchanged(string ExternalId);

/// <summary>Result of an idempotent upsert (C# 15 union).</summary>
public union UpsertOutcome(Created, Revised, Unchanged);

public sealed class IngestionStats
{
    public int CreatedCount { get; private set; }
    public int RevisedCount { get; private set; }
    public int UnchangedCount { get; private set; }
    public int Total => CreatedCount + RevisedCount + UnchangedCount;
    public bool HasChanges => CreatedCount + RevisedCount > 0;

    public void Track(UpsertOutcome outcome)
    {
        switch (outcome)
        {
            case Created: CreatedCount++; break;
            case Revised: RevisedCount++; break;
            case Unchanged: UnchangedCount++; break;
        }
    }
}
