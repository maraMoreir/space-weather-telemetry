using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SpaceWeather.Infrastructure.Coordination;
using SpaceWeather.Infrastructure.Nasa;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;

namespace SpaceWeather.Tests;

public class RequestBudgetTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Monitor(NasaOptions value) : IOptionsMonitor<NasaOptions>
    {
        public NasaOptions CurrentValue => value;
        public NasaOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<NasaOptions, string?> listener) => null;
    }

    private sealed class MeterFactory : System.Diagnostics.Metrics.IMeterFactory
    {
        public System.Diagnostics.Metrics.Meter Create(System.Diagnostics.Metrics.MeterOptions options) => new(options);
        public void Dispose() { }
    }

    private static (NasaRequestBudget Budget, Clock Clock) Create(NasaOptions o)
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero));
        return (new NasaRequestBudget(new Monitor(o), clock, new SpaceWeatherTelemetry(new MeterFactory()), NullLogger<NasaRequestBudget>.Instance), clock);
    }

    [Fact]
    public void Demo_key_gets_conservative_defaults()
    {
        var (budget, _) = Create(new NasaOptions { ApiKey = "DEMO_KEY" });
        Assert.Equal((25, 45), budget.Limits);
        var (personal, _) = Create(new NasaOptions { ApiKey = "abc123" });
        Assert.Equal(900, personal.Limits.PerHour);
    }

    [Fact]
    public void Refuses_locally_once_hourly_budget_is_used_and_recovers_after_an_hour()
    {
        var (budget, clock) = Create(new NasaOptions { ApiKey = "DEMO_KEY", Budget = new() { MaxRequestsPerHour = 3, MaxRequestsPerDay = 10 } });
        for (var i = 0; i < 3; i++) budget.Reserve("/DONKI/FLR");
        Assert.Throws<NasaBudgetExceededException>(() => budget.Reserve("/DONKI/FLR"));

        clock.Now = clock.Now.AddMinutes(61);
        budget.Reserve("/DONKI/FLR");
        Assert.Equal((1, 4), budget.Usage);
    }

    [Fact]
    public void Daily_budget_is_enforced()
    {
        var (budget, clock) = Create(new NasaOptions { ApiKey = "DEMO_KEY", Budget = new() { MaxRequestsPerHour = 100, MaxRequestsPerDay = 2 } });
        budget.Reserve("a");
        clock.Now = clock.Now.AddHours(3);
        budget.Reserve("a");
        clock.Now = clock.Now.AddHours(3);
        Assert.Throws<NasaBudgetExceededException>(() => budget.Reserve("a"));
    }

    [Fact]
    public void Remaining_zero_from_nasa_pauses_until_next_hour()
    {
        var (budget, clock) = Create(new NasaOptions { ApiKey = "key" });
        budget.Observe(0);
        Assert.Throws<NasaBudgetExceededException>(() => budget.Reserve("a"));
        clock.Now = clock.Now.AddMinutes(31); // 11:01
        budget.Reserve("a");
    }
}

public class LockTests
{
    [Fact]
    public void Advisory_lock_keys_are_stable_and_distinct()
    {
        Assert.Equal(PostgresAdvisoryLock.KeyFor("ingestion:DONKI ingestion"), PostgresAdvisoryLock.KeyFor("ingestion:DONKI ingestion"));
        Assert.NotEqual(PostgresAdvisoryLock.KeyFor("ingestion:DONKI ingestion"), PostgresAdvisoryLock.KeyFor("ingestion:NeoWs ingestion"));
    }

    [Fact]
    public async Task In_process_lock_is_exclusive_until_released()
    {
        var locks = new InProcessLock();
        var first = await locks.TryAcquireAsync("x", CancellationToken.None);
        Assert.NotNull(first);
        Assert.Null(await locks.TryAcquireAsync("x", CancellationToken.None));
        await first!.DisposeAsync();
        Assert.NotNull(await locks.TryAcquireAsync("x", CancellationToken.None));
    }
}

public class OutboxSignalTests
{
    [Fact]
    public async Task Notify_wakes_the_dispatcher_before_the_poll_interval()
    {
        var signal = new SpaceWeather.Infrastructure.Messaging.OutboxSignal();
        signal.Notify();
        signal.Notify(); // coalesced
        var started = System.Diagnostics.Stopwatch.StartNew();
        await signal.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Without_notify_it_returns_after_the_poll_interval()
    {
        var signal = new SpaceWeather.Infrastructure.Messaging.OutboxSignal();
        var started = System.Diagnostics.Stopwatch.StartNew();
        await signal.WaitAsync(TimeSpan.FromMilliseconds(150), CancellationToken.None);
        Assert.True(started.Elapsed >= TimeSpan.FromMilliseconds(100));
    }
}
