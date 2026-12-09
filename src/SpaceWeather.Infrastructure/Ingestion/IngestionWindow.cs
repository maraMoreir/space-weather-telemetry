namespace SpaceWeather.Infrastructure.Ingestion;

public readonly record struct DateWindow(DateOnly Start, DateOnly End);

public static class IngestionWindow
{
    /// <summary>
    /// DONKI window: resume from the last processed end date minus an overlap (retroactive revisions),
    /// or look back <paramref name="initialLookbackDays"/> on the first run; never wider than <paramref name="maxWindowDays"/>.
    /// </summary>
    public static DateWindow ForDonki(DateTime? lastWindowEndUtc, DateTime nowUtc, int initialLookbackDays, int overlapDays, int maxWindowDays)
    {
        var today = DateOnly.FromDateTime(nowUtc);
        var start = lastWindowEndUtc is { } last
            ? DateOnly.FromDateTime(last).AddDays(-overlapDays)
            : today.AddDays(-initialLookbackDays);
        if (start > today) start = today;
        if (today.DayNumber - start.DayNumber > maxWindowDays) start = today.AddDays(-maxWindowDays);
        return new DateWindow(start, today);
    }

    /// <summary>NeoWs window: forward-looking feed (max 7 days per request) with a small overlap into the past.</summary>
    public static DateWindow ForNeoWs(DateTime nowUtc, int overlapDays, int lookAheadDays)
    {
        var today = DateOnly.FromDateTime(nowUtc);
        var start = today.AddDays(-Math.Max(0, overlapDays));
        var end = today.AddDays(Math.Max(0, lookAheadDays));
        if (end.DayNumber - start.DayNumber > 7) end = start.AddDays(7);
        return new DateWindow(start, end);
    }
}
