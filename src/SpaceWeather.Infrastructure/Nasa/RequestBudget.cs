using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;

namespace SpaceWeather.Infrastructure.Nasa;

public sealed class NasaBudgetExceededException(string message) : Exception(message);

/// <summary>
/// Limita as chamadas à NASA por hora e por dia, para não estourar a cota da chave (DEMO_KEY é bem restrita).
/// </summary>
public sealed class NasaRequestBudget(IOptionsMonitor<NasaOptions> options, TimeProvider clock, SpaceWeatherTelemetry telemetry, ILogger<NasaRequestBudget> logger)
{
    private const int DemoKeyPerHour = 25;
    private const int DemoKeyPerDay = 45;
    private const int PersonalKeyPerHour = 900;
    private const int PersonalKeyPerDay = 20_000;

    private readonly Lock _gate = new();
    private readonly Queue<DateTimeOffset> _sent = new();
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public (int PerHour, int PerDay) Limits
    {
        get
        {
            var nasaOptions = options.CurrentValue;
            var isDemoKey = string.Equals(nasaOptions.ApiKey, "DEMO_KEY", StringComparison.Ordinal);
            return (
                nasaOptions.Budget.MaxRequestsPerHour ?? (isDemoKey ? DemoKeyPerHour : PersonalKeyPerHour),
                nasaOptions.Budget.MaxRequestsPerDay ?? (isDemoKey ? DemoKeyPerDay : PersonalKeyPerDay));
        }
    }

    public (int LastHour, int LastDay) Usage
    {
        get
        {
            lock (_gate)
            {
                var now = clock.GetUtcNow();
                EvictRequestsOlderThanOneDay(now);
                var oneHourAgo = now.AddHours(-1);
                return (_sent.Count(sentAt => sentAt > oneHourAgo), _sent.Count);
            }
        }
    }

    public void Reserve(string endpoint)
    {
        var now = clock.GetUtcNow();
        var (perHour, perDay) = Limits;
        lock (_gate)
        {
            EvictRequestsOlderThanOneDay(now);
            var oneHourAgo = now.AddHours(-1);
            var lastHour = _sent.Count(sentAt => sentAt > oneHourAgo);
            string? reason = now < _pausedUntil ? $"NASA reported quota exhausted; paused until {_pausedUntil:HH:mm}Z"
                : lastHour >= perHour ? $"hourly budget {perHour} reached"
                : _sent.Count >= perDay ? $"daily budget {perDay} reached"
                : null;

            if (reason is not null)
            {
                telemetry.BudgetRejections.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
                throw new NasaBudgetExceededException($"NASA request budget: {reason}.");
            }
            _sent.Enqueue(now);
        }
    }

    public void ApplyRemainingQuota(int? remaining)
    {
        if (remaining is not 0) return;
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            _pausedUntil = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
        }
        logger.LogWarning("NASA X-RateLimit-Remaining is 0; pausing outbound calls until {Until:HH:mm}Z", _pausedUntil);
    }

    private void EvictRequestsOlderThanOneDay(DateTimeOffset now)
    {
        while (_sent.Count > 0 && _sent.Peek() <= now.AddDays(-1)) _sent.Dequeue();
    }
}
