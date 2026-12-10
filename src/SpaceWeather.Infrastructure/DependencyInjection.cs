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
    public static IServiceCollection AddSpaceWeatherInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NasaOptions>().Bind(configuration.GetSection(NasaOptions.Section))
            .Validate(nasa => !string.IsNullOrWhiteSpace(nasa.ApiKey), "Nasa:ApiKey must be configured (use DEMO_KEY for development).")
            .ValidateOnStart();
        services.AddOptions<IngestionOptions>().Bind(configuration.GetSection(IngestionOptions.Section))
            .Validate(ingestion => ingestion.NeoWs.LookAheadDays is >= 0 and <= NeoWsClient.MaxFeedDays, "Ingestion:NeoWs:LookAheadDays must be 0..7.")
            .Validate(ingestion => ingestion.Donki.Interval >= TimeSpan.FromMinutes(1) && ingestion.NeoWs.Interval >= TimeSpan.FromMinutes(1), "Intervals must be ≥ 1 minute.")
            .ValidateOnStart();
        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.Section));
        services.Configure<MessagingOptions>(configuration.GetSection(MessagingOptions.Section));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SpaceWeatherTelemetry>();
        services.AddSingleton(configuration.GetSection("RiskPolicy").Get<RiskPolicy>() ?? RiskPolicy.Default);
        services.AddSingleton<SpaceWeatherRiskEngine>();

        var connectionString = PostgresConnection.Resolve(configuration);
        services.AddDbContext<SpaceWeatherDbContext>(dbOptions => dbOptions.UseNpgsql(connectionString));
        services.AddSingleton<IDistributedLock, PostgresAdvisoryLock>();

        services.AddSingleton<NasaRequestBudget>();
        services.AddTransient<NasaApiKeyHandler>();
        services.AddTransient<NasaQuotaHandler>();
        AddNasaClient<IDonkiClient, DonkiClient>(services, "nasa-donki", nasa => nasa.DonkiBaseUrl, usesApiNasaGov: false);
        AddNasaClient<INeoWsClient, NeoWsClient>(services, "nasa-neows", nasa => nasa.BaseUrl, usesApiNasaGov: true);

        services.AddScoped<DonkiIngestionService>();
        services.AddScoped<NeoWsIngestionService>();
        services.AddScoped<SpaceWeatherQueries>();
        services.AddScoped<IntegrationEventRouter>();

        var messaging = configuration.GetSection(MessagingOptions.Section).Get<MessagingOptions>() ?? new MessagingOptions();
        if (messaging.Transport == MessagingTransport.RabbitMq)
        {
            services.AddSingleton<RabbitMqConnection>();
            services.AddSingleton<IIntegrationEventBus, RabbitMqBus>();
            services.AddHostedService<RabbitMqConsumer>();
        }
        else
        {
            services.AddSingleton<InProcessBus>();
            services.AddSingleton<IIntegrationEventBus>(provider => provider.GetRequiredService<InProcessBus>());
            services.AddHostedService<InProcessConsumer>();
        }

        services.AddSingleton<OutboxSignal>();
        services.AddHostedService<OutboxDispatcher>();
        services.AddHostedService<DonkiIngestionWorker>();
        services.AddHostedService<NeoWsIngestionWorker>();
        return services;
    }

    /// <summary>
    /// Registra um cliente HTTP da NASA com timeout, retry e circuit breaker.
    /// A chave e o controle de cota só valem para o api.nasa.gov; o DONKI fica no CCMC e não usa chave.
    /// </summary>
    private static void AddNasaClient<TClient, TImplementation>(
        IServiceCollection services, string pipelineName, Func<NasaOptions, Uri> baseUrl, bool usesApiNasaGov)
        where TClient : class where TImplementation : class, TClient
    {
        var builder = services.AddHttpClient<TClient, TImplementation>((provider, http) =>
            {
                var nasaOptions = provider.GetRequiredService<IOptions<NasaOptions>>().Value;
                http.BaseAddress = baseUrl(nasaOptions);
                http.Timeout = Timeout.InfiniteTimeSpan;
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SpaceWeatherTelemetry/1.0");
            });
        if (usesApiNasaGov) builder.AddHttpMessageHandler<NasaApiKeyHandler>();
        builder.AddResilienceHandler(pipelineName, (pipeline, context) =>
            {
                var nasaOptions = context.ServiceProvider.GetRequiredService<IOptions<NasaOptions>>().Value;
                pipeline
                    .AddTimeout(TimeSpan.FromSeconds(nasaOptions.TotalTimeoutSeconds))
                    .AddRetry(new HttpRetryStrategyOptions
                    {
                        MaxRetryAttempts = nasaOptions.MaxRetryAttempts,
                        BackoffType = DelayBackoffType.Exponential,
                        UseJitter = true,
                        Delay = TimeSpan.FromSeconds(2),
                        ShouldRetryAfterHeader = true,
                    })
                    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                    {
                        FailureRatio = 0.5,
                        MinimumThroughput = 4,
                        SamplingDuration = TimeSpan.FromSeconds(Math.Max(60, nasaOptions.AttemptTimeoutSeconds * 3)),
                        BreakDuration = TimeSpan.FromSeconds(nasaOptions.CircuitBreakDurationSeconds),
                    })
                    .AddTimeout(TimeSpan.FromSeconds(nasaOptions.AttemptTimeoutSeconds));
            });
        if (usesApiNasaGov) builder.AddHttpMessageHandler<NasaQuotaHandler>();
    }
}
