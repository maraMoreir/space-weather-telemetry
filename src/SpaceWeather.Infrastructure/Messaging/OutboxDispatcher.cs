using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Infrastructure.Messaging;

public sealed class OutboxDispatcher(
    IServiceScopeFactory scopes,
    IIntegrationEventBus bus,
    OutboxSignal signal,
    SpaceWeatherTelemetry telemetry,
    IOptions<OutboxOptions> options,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private readonly OutboxOptions _opt = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await DispatchBatchAsync(stoppingToken) == _opt.BatchSize) { }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Outbox dispatch cycle failed");
            }

            await signal.WaitAsync(_opt.PollInterval, stoppingToken);
        }
    }

    internal async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var batch = db.Database.IsNpgsql()
            ? await db.OutboxMessages
                .FromSql($"""
                    SELECT * FROM "OutboxMessages"
                    WHERE "ProcessedAtUtc" IS NULL AND "Attempts" < {_opt.MaxAttempts}
                    ORDER BY "OccurredAtUtc"
                    LIMIT {_opt.BatchSize}
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(ct)
            : await db.OutboxMessages
                .Where(m => m.ProcessedAtUtc == null && m.Attempts < _opt.MaxAttempts)
                .OrderBy(m => m.OccurredAtUtc)
                .Take(_opt.BatchSize)
                .ToListAsync(ct);

        foreach (var message in batch)
        {
            try
            {
                if (!IntegrationEventTypes.ByName.TryGetValue(message.Type, out var type))
                    throw new InvalidOperationException($"Unknown outbox message type '{message.Type}'.");

                var integrationEvent = (IntegrationEvent)JsonSerializer.Deserialize(message.Payload, type, SpaceWeatherDbContext.Json)!;
                await bus.PublishAsync(integrationEvent, ct);

                message.ProcessedAtUtc = DateTime.UtcNow;
                telemetry.OutboxPublished.Add(1, new KeyValuePair<string, object?>("type", message.Type));
                if (integrationEvent is AlertRaisedIntegrationEvent raised)
                {
                    telemetry.AlertsEmitted.Add(1,
                        new KeyValuePair<string, object?>("level", raised.Alert.Level),
                        new KeyValuePair<string, object?>("category", raised.Alert.Category));
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                message.Attempts++;
                message.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                logger.LogWarning(ex, "Failed to publish outbox message {Id} ({Type}), attempt {Attempt}", message.Id, message.Type, message.Attempts);
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }
}
