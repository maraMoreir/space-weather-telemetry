using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;

namespace SpaceWeather.Infrastructure.Nasa;

public sealed class NasaBudgetExceededException(string message) : Exception(message);

/// <summary>
/// Client-side quota guard for api.nasa.gov. DEMO_KEY allows ~30 req/h and ~50 req/day per IP; personal keys ~1000 req/h.
/// Requests beyond the budget are refused locally (never sent) so the key is not locked out. The budget also honours
/// X-RateLimit-Remaining: 0 by pausing until the next hour.
/// </summary>
public sealed class NasaRequestBudget(IOptionsMonitor<NasaOptions> options, TimeProvider clock, SpaceWeatherTelemetry telemetry, ILogger<NasaRequestBudget> logger)
{
    private readonly Lock _gate = new();
    private readonly Queue<DateTimeOffset> _sent = new();
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    public (int PerHour, int PerDay) Limits
    {
        get
        {
            var o = options.CurrentValue;
            var demo = string.Equals(o.ApiKey, "DEMO_KEY", StringComparison.Ordinal);
            return (o.Budget.MaxRequestsPerHour ?? (demo ? 25 : 900), o.Budget.MaxRequestsPerDay ?? (demo ? 45 : 20_000));
        }
    }

    public (int LastHour, int LastDay) Usage
    {
        get
        {
            lock (_gate)
            {
                Trim(clock.GetUtcNow());
                var hourAgo = clock.GetUtcNow().AddHours(-1);
                return (_sent.Count(t => t > hourAgo), _sent.Count);
            }
        }
    }

    public void Reserve(string endpoint)
    {
        var now = clock.GetUtcNow();
        var (perHour, perDay) = Limits;
        lock (_gate)
        {
            Trim(now);
            var lastHour = _sent.Count(t => t > now.AddHours(-1));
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

    public void Observe(int? remaining)
    {
        if (remaining is not 0) return;
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            _pausedUntil = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
        }
        logger.LogWarning("NASA X-RateLimit-Remaining is 0; pausing outbound calls until {Until:HH:mm}Z", _pausedUntil);
    }

    private void Trim(DateTimeOffset now)
    {
        while (_sent.Count > 0 && _sent.Peek() <= now.AddDays(-1)) _sent.Dequeue();
    }
}
