using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Infrastructure.Coordination;
using SpaceWeather.Infrastructure.Options;

namespace SpaceWeather.Infrastructure.Ingestion;

public abstract class PeriodicIngestionWorker(IServiceScopeFactory scopes, IDistributedLock distributedLock, ILogger logger) : BackgroundService
{
    protected abstract bool Enabled { get; }
    protected abstract TimeSpan Interval { get; }
    protected abstract TimeSpan StartupDelay { get; }
    protected abstract string Name { get; }
    protected abstract string LockKey { get; }
    protected abstract Task RunOnceAsync(IServiceProvider services, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
        {
            logger.LogInformation("{Worker} disabled by configuration", Name);
            return;
        }

        await Task.Delay(StartupDelay, stoppingToken);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var handle = await distributedLock.TryAcquireAsync(LockKey, stoppingToken);
                if (handle is not null)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await RunOnceAsync(scope.ServiceProvider, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "{Worker} cycle failed", Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class DonkiIngestionWorker(IServiceScopeFactory scopes, IDistributedLock distributedLock, IOptions<IngestionOptions> options, ILogger<DonkiIngestionWorker> logger)
    : PeriodicIngestionWorker(scopes, distributedLock, logger)
{
    protected override bool Enabled => options.Value.Donki.Enabled;
    protected override TimeSpan Interval => options.Value.Donki.Interval;
    protected override TimeSpan StartupDelay => options.Value.Donki.StartupDelay;
    protected override string Name => "DONKI ingestion";
    protected override string LockKey => "ingestion:donki";

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<DonkiIngestionService>().RunAsync(ct);
}

public sealed class NeoWsIngestionWorker(IServiceScopeFactory scopes, IDistributedLock distributedLock, IOptions<IngestionOptions> options, ILogger<NeoWsIngestionWorker> logger)
    : PeriodicIngestionWorker(scopes, distributedLock, logger)
{
    protected override bool Enabled => options.Value.NeoWs.Enabled;
    protected override TimeSpan Interval => options.Value.NeoWs.Interval;
    protected override TimeSpan StartupDelay => options.Value.NeoWs.StartupDelay;
    protected override string Name => "NeoWs ingestion";
    protected override string LockKey => "ingestion:neows";

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<NeoWsIngestionService>().RunAsync(ct);
}
