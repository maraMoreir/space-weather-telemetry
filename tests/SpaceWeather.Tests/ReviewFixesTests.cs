using System.Diagnostics.Metrics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Alerts;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.Events;
using SpaceWeather.Domain.SolarEvents;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Messaging;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Tests;

public sealed class OutboxDispatcherTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _services = new ServiceCollection()
            .AddDbContext<SpaceWeatherDbContext>(dbOptions => dbOptions.UseSqlite(_connection))
            .BuildServiceProvider();
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Failed_publish_uses_one_attempt_per_cycle_instead_of_burning_all_retries()
    {
        await SeedOutboxAsync(messageCount: 3);
        var dispatcher = CreateDispatcher(new FailingBus(), batchSize: 3);

        var published = await dispatcher.DispatchBatchAsync(CancellationToken.None);

        Assert.Equal(0, published);
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>();
        Assert.All(await db.OutboxMessages.ToListAsync(), message => Assert.Equal(1, message.Attempts));
    }

    [Fact]
    public async Task Successful_publish_marks_messages_processed()
    {
        await SeedOutboxAsync(messageCount: 2);
        var dispatcher = CreateDispatcher(new RecordingBus(), batchSize: 10);

        var published = await dispatcher.DispatchBatchAsync(CancellationToken.None);

        Assert.Equal(2, published);
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>();
        Assert.All(await db.OutboxMessages.ToListAsync(), message => Assert.NotNull(message.ProcessedAtUtc));
    }

    private async Task SeedOutboxAsync(int messageCount)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>();
        for (var index = 0; index < messageCount; index++)
            db.AddToOutbox(new AlertAcknowledgedIntegrationEvent(Guid.NewGuid(), "operadora", DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private OutboxDispatcher CreateDispatcher(IIntegrationEventBus bus, int batchSize) => new(
        _services.GetRequiredService<IServiceScopeFactory>(),
        bus,
        new OutboxSignal(),
        new SpaceWeatherTelemetry(new TestMeterFactory()),
        Microsoft.Extensions.Options.Options.Create(new OutboxOptions { BatchSize = batchSize, MaxAttempts = 10 }),
        NullLogger<OutboxDispatcher>.Instance);

    private sealed class FailingBus : IIntegrationEventBus
    {
        public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken ct) =>
            Task.FromException(new InvalidOperationException("broker offline"));
    }

    private sealed class RecordingBus : IIntegrationEventBus
    {
        public List<IntegrationEvent> Published { get; } = [];

        public Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken ct)
        {
            Published.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        public Meter Create(MeterOptions options) => new(options);
        public void Dispose() { }
    }
}

public sealed class DomainEventDispatchTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewDb();
        await db.Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync() => _connection.DisposeAsync().AsTask();

    private SpaceWeatherDbContext NewDb() =>
        new(new DbContextOptionsBuilder<SpaceWeatherDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task SaveChanges_overload_with_accept_flag_still_dispatches_domain_events()
    {
        await using var db = NewDb();
        var flare = RiskEngineTests.Flare("X12");
        flare.ApplyAssessment(new SpaceWeather.Domain.Risk.RiskAssessment(RiskLevel.Critical, ["fator"]));
        db.SolarEvents.Add(flare);

        await db.SaveChangesAsync(acceptAllChangesOnSuccess: true);

        Assert.True(await db.Alerts.AnyAsync());
        Assert.True(await db.OutboxMessages.AnyAsync());
    }
}

public class AlertPolicyTests
{
    [Theory]
    [InlineData(SolarEventKind.FLR, AlertCategory.SolarFlare)]
    [InlineData(SolarEventKind.CME, AlertCategory.CoronalMassEjection)]
    [InlineData(SolarEventKind.GST, AlertCategory.GeomagneticStorm)]
    public void Critical_solar_event_maps_to_its_own_category(SolarEventKind kind, AlertCategory expected)
    {
        var alert = AlertPolicy.ToAlert(new CriticalSpaceWeatherDetected(kind, "EVT-1", RiskLevel.High, ["fator"], DateTime.UtcNow));

        Assert.NotNull(alert);
        Assert.Equal(expected, alert.Category);
    }

    [Fact]
    public void Composite_critical_condition_maps_to_composite_category()
    {
        var alert = AlertPolicy.ToAlert(new CriticalSpaceWeatherDetected(null, null, RiskLevel.High, ["fator"], DateTime.UtcNow));

        Assert.Equal(AlertCategory.CompositeSpaceWeather, alert?.Category);
    }
}
