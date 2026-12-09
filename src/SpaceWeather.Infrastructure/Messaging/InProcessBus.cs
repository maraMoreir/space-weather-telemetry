using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Application.Contracts;

namespace SpaceWeather.Infrastructure.Messaging;

/// <summary>Default transport: bounded in-memory channel + internal consumer (single instance deployments).</summary>
public sealed class InProcessBus : IIntegrationEventBus
{
    private readonly Channel<SpaceWeatherIntegrationEvent> _channel =
        Channel.CreateBounded<SpaceWeatherIntegrationEvent>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.Wait });

    public ChannelReader<SpaceWeatherIntegrationEvent> Reader => _channel.Reader;

    public async Task PublishAsync(IntegrationEvent integrationEvent, CancellationToken ct) =>
        await _channel.Writer.WriteAsync(IntegrationEventTypes.Wrap(integrationEvent), ct);
}

public sealed class InProcessConsumer(InProcessBus bus, IServiceScopeFactory scopes, ILogger<InProcessConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in bus.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IntegrationEventRouter>().RouteAsync(message, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "In-process consumer failed to route message");
            }
        }
    }
}
