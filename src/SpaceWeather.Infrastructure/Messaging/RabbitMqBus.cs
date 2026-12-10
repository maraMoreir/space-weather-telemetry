using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Infrastructure.Messaging;

public sealed class RabbitMqConnection(IOptions<MessagingOptions> options) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public RabbitMqOptions Options => options.Value.RabbitMq;

    public async Task<IConnection> GetAsync(CancellationToken ct)
    {
        if (_connection is { IsOpen: true }) return _connection;
        await _gate.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true }) return _connection;
            var factory = new ConnectionFactory { Uri = Options.Uri, ClientProvidedName = "space-weather-telemetry" };
            _connection = await factory.CreateConnectionAsync(ct);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _gate.Dispose();
    }
}

public sealed class RabbitMqBus(RabbitMqConnection connection) : IIntegrationEventBus
{
    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken ct)
    {
        var rabbitConnection = await connection.GetAsync(ct);
        await using var channel = await rabbitConnection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);
        await channel.ExchangeDeclareAsync(connection.Options.Exchange, ExchangeType.Fanout, durable: true, cancellationToken: ct);

        var eventType = integrationEvent.GetType().Name;
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), SpaceWeatherDbContext.Json));
        var properties = new BasicProperties
        {
            MessageId = integrationEvent.Id.ToString(),
            Type = eventType,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
        };
        await channel.BasicPublishAsync(connection.Options.Exchange, routingKey: eventType, mandatory: false, basicProperties: properties, body: body, cancellationToken: ct);
    }
}

public sealed class RabbitMqConsumer(RabbitMqConnection connection, IServiceScopeFactory scopes, ILogger<RabbitMqConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var rabbitConnection = await connection.GetAsync(stoppingToken);
                await using var channel = await rabbitConnection.CreateChannelAsync(cancellationToken: stoppingToken);
                await channel.ExchangeDeclareAsync(connection.Options.Exchange, ExchangeType.Fanout, durable: true, cancellationToken: stoppingToken);
                var queue = await channel.QueueDeclareAsync(queue: "", durable: false, exclusive: true, autoDelete: true, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(queue.QueueName, connection.Options.Exchange, routingKey: "", cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    try
                    {
                        if (delivery.BasicProperties.Type is { } typeName && IntegrationEventTypes.ByName.TryGetValue(typeName, out var eventType) &&
                            JsonSerializer.Deserialize(delivery.Body.Span, eventType, SpaceWeatherDbContext.Json) is IntegrationEvent integrationEvent)
                        {
                            await using var scope = scopes.CreateAsyncScope();
                            await scope.ServiceProvider.GetRequiredService<IntegrationEventRouter>()
                                .RouteAsync(IntegrationEventTypes.Wrap(integrationEvent), stoppingToken);
                        }
                        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to handle RabbitMQ message {MessageId}", delivery.BasicProperties.MessageId);
                        await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                    }
                };
                await channel.BasicConsumeAsync(queue.QueueName, autoAck: false, consumer, stoppingToken);
                logger.LogInformation("RabbitMQ consumer bound to exchange {Exchange}", connection.Options.Exchange);

                while (channel.IsOpen && !stoppingToken.IsCancellationRequested)
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "RabbitMQ consumer disconnected; retrying in 10s");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }
}
