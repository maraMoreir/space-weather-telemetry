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
    private readonly OutboxOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await DispatchBatchAsync(stoppingToken) == _options.BatchSize) { }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Outbox dispatch cycle failed");
            }

            await signal.WaitAsync(_options.PollInterval, stoppingToken);
        }
    }

    /// <summary>
    /// Publica um lote pendente e devolve quantas mensagens foram publicadas com sucesso.
    /// Se alguma falhar, o laço para e só tenta de novo no próximo intervalo, evitando gastar todas as tentativas de uma vez.
    /// </summary>
    internal async Task<int> DispatchBatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var batch = db.Database.IsNpgsql()
            ? await db.OutboxMessages
                .FromSql($"""
                    SELECT * FROM "OutboxMessages"
                    WHERE "ProcessedAtUtc" IS NULL AND "Attempts" < {_options.MaxAttempts}
                    ORDER BY "OccurredAtUtc"
                    LIMIT {_options.BatchSize}
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(ct)
            : await db.OutboxMessages
                .Where(message => message.ProcessedAtUtc == null && message.Attempts < _options.MaxAttempts)
                .OrderBy(message => message.OccurredAtUtc)
                .Take(_options.BatchSize)
                .ToListAsync(ct);

        var publishedCount = 0;
        foreach (var message in batch)
        {
            try
            {
                if (!IntegrationEventTypes.ByName.TryGetValue(message.Type, out var eventType))
                    throw new InvalidOperationException($"Unknown outbox message type '{message.Type}'.");

                var integrationEvent = (IntegrationEvent)JsonSerializer.Deserialize(message.Payload, eventType, SpaceWeatherDbContext.Json)!;
                await bus.PublishAsync(integrationEvent, ct);

                message.ProcessedAtUtc = DateTime.UtcNow;
                publishedCount++;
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
                message.LastError = IngestionCheckpoint.Truncate(ex.Message);
                logger.LogWarning(ex, "Failed to publish outbox message {Id} ({Type}), attempt {Attempt}", message.Id, message.Type, message.Attempts);
                if (message.Attempts >= _options.MaxAttempts)
                    logger.LogError("Outbox message {Id} ({Type}) gave up after {Attempts} attempts", message.Id, message.Type, message.Attempts);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return publishedCount;
    }
}
