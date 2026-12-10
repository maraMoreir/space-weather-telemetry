namespace SpaceWeather.Infrastructure.Ingestion;

public readonly record struct DateWindow(DateOnly Start, DateOnly End);

public static class IngestionWindow
{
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

    public static DateWindow ForNeoWs(DateTime nowUtc, int overlapDays, int lookAheadDays)
    {
        var today = DateOnly.FromDateTime(nowUtc);
        var start = today.AddDays(-Math.Max(0, overlapDays));
        var end = today.AddDays(Math.Max(0, lookAheadDays));
        if (end.DayNumber - start.DayNumber > 7) end = start.AddDays(7);
        return new DateWindow(start, end);
    }
}
