using Microsoft.Extensions.Configuration;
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

    private static (NasaRequestBudget Budget, Clock Clock) Create(NasaOptions nasaOptions)
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero));
        return (new NasaRequestBudget(new Monitor(nasaOptions), clock, new SpaceWeatherTelemetry(new MeterFactory()), NullLogger<NasaRequestBudget>.Instance), clock);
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
        for (var request = 0; request < 3; request++) budget.Reserve("/DONKI/FLR");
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
        budget.ApplyRemainingQuota(0);
        Assert.Throws<NasaBudgetExceededException>(() => budget.Reserve("a"));
        clock.Now = clock.Now.AddMinutes(31);
        budget.Reserve("a");
    }
}

public class LockTests
{
    [Fact]
    public void Advisory_lock_keys_are_stable_and_distinct()
    {
        Assert.Equal(PostgresAdvisoryLock.KeyFor("ingestion:donki"), PostgresAdvisoryLock.KeyFor("ingestion:donki"));
        Assert.NotEqual(PostgresAdvisoryLock.KeyFor("ingestion:donki"), PostgresAdvisoryLock.KeyFor("ingestion:neows"));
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
        signal.Notify();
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

public class PostgresConnectionTests
{
    private static Microsoft.Extensions.Configuration.IConfiguration Config(params (string Key, string Value)[] values) =>
        new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)))
            .Build();

    [Fact]
    public void Neon_style_url_is_converted_to_npgsql_format()
    {
        var connectionString = SpaceWeather.Infrastructure.Persistence.PostgresConnection.FromUrl(
            "postgresql://neondb_owner:p%40ss@ep-cool-1234.us-east-2.aws.neon.tech/neondb?sslmode=require&channel_binding=require");
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("ep-cool-1234.us-east-2.aws.neon.tech", builder.Host);
        Assert.Equal(5432, builder.Port);
        Assert.Equal("neondb", builder.Database);
        Assert.Equal("neondb_owner", builder.Username);
        Assert.Equal("p@ss", builder.Password);
        Assert.Equal(Npgsql.SslMode.Require, builder.SslMode);
        Assert.Equal(Npgsql.ChannelBinding.Require, builder.ChannelBinding);
    }

    [Fact]
    public void Unpooled_url_wins_over_pooled_url_and_appsettings()
    {
        var connectionString = SpaceWeather.Infrastructure.Persistence.PostgresConnection.Resolve(Config(
            ("ConnectionStrings:SpaceWeather", "Host=localhost;Database=local"),
            ("DATABASE_URL", "postgresql://u:p@ep-x-pooler.neon.tech/db"),
            ("DATABASE_URL_UNPOOLED", "postgresql://u:p@ep-x.neon.tech/db")));
        Assert.Equal("ep-x.neon.tech", new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Host);
    }

    [Fact]
    public void Connection_string_setting_may_hold_a_url()
    {
        var connectionString = SpaceWeather.Infrastructure.Persistence.PostgresConnection.Resolve(Config(
            ("ConnectionStrings:SpaceWeather", "postgresql://u:p@ep-x.neon.tech/neondb?sslmode=require")));
        Assert.Equal("ep-x.neon.tech", new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Host);
    }

    [Fact]
    public void Falls_back_to_connection_string_when_no_url_is_set()
    {
        var connectionString = SpaceWeather.Infrastructure.Persistence.PostgresConnection.Resolve(Config(("ConnectionStrings:SpaceWeather", "Host=localhost;Database=local")));
        Assert.Equal("Host=localhost;Database=local", connectionString);
    }
}
