using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Domain.Risk;
using SpaceWeather.Infrastructure.Coordination;
using SpaceWeather.Infrastructure.Ingestion;
using SpaceWeather.Infrastructure.Messaging;
using SpaceWeather.Infrastructure.Nasa;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;
using SpaceWeather.Infrastructure.Persistence;
using SpaceWeather.Infrastructure.Queries;

namespace SpaceWeather.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSpaceWeatherInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<NasaOptions>().Bind(config.GetSection(NasaOptions.Section))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "Nasa:ApiKey must be configured (use DEMO_KEY for development).")
            .ValidateOnStart();
        services.AddOptions<IngestionOptions>().Bind(config.GetSection(IngestionOptions.Section))
            .Validate(o => o.NeoWs.LookAheadDays is >= 0 and <= 7, "Ingestion:NeoWs:LookAheadDays must be 0..7.")
            .Validate(o => o.Donki.Interval >= TimeSpan.FromMinutes(1) && o.NeoWs.Interval >= TimeSpan.FromMinutes(1), "Intervals must be ≥ 1 minute.")
            .ValidateOnStart();
        services.Configure<OutboxOptions>(config.GetSection(OutboxOptions.Section));
        services.Configure<MessagingOptions>(config.GetSection(MessagingOptions.Section));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SpaceWeatherTelemetry>();
        services.AddSingleton(config.GetSection("RiskPolicy").Get<RiskPolicy>() ?? RiskPolicy.Default);
        services.AddSingleton<SpaceWeatherRiskEngine>();

        var connectionString = config.GetConnectionString("SpaceWeather")
            ?? throw new InvalidOperationException("ConnectionStrings:SpaceWeather (PostgreSQL) is not configured.");
        services.AddDbContext<SpaceWeatherDbContext>(o =>
            o.UseNpgsql(connectionString));
        services.AddSingleton<IDistributedLock, PostgresAdvisoryLock>();

        // NASA HTTP: api key (outer) → resilience (total timeout, retry w/ jitter, circuit breaker, attempt timeout) → 429 observer (per attempt).
        services.AddSingleton<NasaRequestBudget>();
        services.AddTransient<NasaApiKeyHandler>();
        services.AddTransient<RateLimitObserverHandler>();
        AddNasaClient<IDonkiClient, DonkiClient>(services, "nasa-donki");
        AddNasaClient<INeoWsClient, NeoWsClient>(services, "nasa-neows");

        services.AddScoped<DonkiIngestionService>();
        services.AddScoped<NeoWsIngestionService>();
        services.AddScoped<SpaceWeatherQueries>();
        services.AddScoped<IntegrationEventRouter>();

        var messaging = config.GetSection(MessagingOptions.Section).Get<MessagingOptions>() ?? new MessagingOptions();
        if (messaging.Transport == MessagingTransport.RabbitMq)
        {
            services.AddSingleton<RabbitMqConnection>();
            services.AddSingleton<IIntegrationEventBus, RabbitMqBus>();
            services.AddHostedService<RabbitMqConsumer>();
        }
        else
        {
            services.AddSingleton<InProcessBus>();
            services.AddSingleton<IIntegrationEventBus>(sp => sp.GetRequiredService<InProcessBus>());
            services.AddHostedService<InProcessConsumer>();
        }

        services.AddSingleton<OutboxSignal>();
        services.AddHostedService<OutboxDispatcher>();
        services.AddHostedService<DonkiIngestionWorker>();
        services.AddHostedService<NeoWsIngestionWorker>();
        return services;
    }

    private static void AddNasaClient<TClient, TImpl>(IServiceCollection services, string pipelineName)
        where TClient : class where TImpl : class, TClient
    {
        var builder = services.AddHttpClient<TClient, TImpl>((sp, http) =>
            {
                var opt = sp.GetRequiredService<IOptions<NasaOptions>>().Value;
                http.BaseAddress = opt.BaseUrl;
                http.Timeout = Timeout.InfiniteTimeSpan; // timeouts are owned by the resilience pipeline
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SpaceWeatherTelemetry/1.0");
            })
            .AddHttpMessageHandler<NasaApiKeyHandler>();
        builder.AddResilienceHandler(pipelineName, (pipeline, context) =>
            {
                var opt = context.ServiceProvider.GetRequiredService<IOptions<NasaOptions>>().Value;
                pipeline
                    .AddTimeout(TimeSpan.FromSeconds(opt.TotalTimeoutSeconds))
                    .AddRetry(new HttpRetryStrategyOptions
                    {
                        // Handles 408, 429, 5xx, HttpRequestException and attempt timeouts; honours Retry-After.
                        MaxRetryAttempts = opt.MaxRetryAttempts,
                        BackoffType = DelayBackoffType.Exponential,
                        UseJitter = true,
                        Delay = TimeSpan.FromSeconds(2),
                        ShouldRetryAfterHeader = true,
                    })
                    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                    {
                        FailureRatio = 0.5,
                        MinimumThroughput = 4,
                        SamplingDuration = TimeSpan.FromSeconds(Math.Max(60, opt.AttemptTimeoutSeconds * 3)),
                        BreakDuration = TimeSpan.FromSeconds(opt.CircuitBreakDurationSeconds),
                    })
                    .AddTimeout(TimeSpan.FromSeconds(opt.AttemptTimeoutSeconds));
            });
        builder.AddHttpMessageHandler<RateLimitObserverHandler>();
    }
}
