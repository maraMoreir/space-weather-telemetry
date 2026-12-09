using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace SpaceWeather.Infrastructure.Observability;

/// <summary>Custom OpenTelemetry instruments (meter + activity source).</summary>
public sealed class SpaceWeatherTelemetry : IDisposable
{
    public const string MeterName = "SpaceWeather.Telemetry";
    public const string ActivitySourceName = "SpaceWeather.Ingestion";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    private readonly Meter _meter;

    public SpaceWeatherTelemetry(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);
        IngestDuration = _meter.CreateHistogram<double>("nasa_ingest_duration_ms", "ms", "Duration of a NASA ingestion run per source.");
        RateLimitHits = _meter.CreateCounter<long>("nasa_rate_limit_hits_total", description: "HTTP 429 responses received from api.nasa.gov.");
        AlertsEmitted = _meter.CreateCounter<long>("alerts_emitted_total", description: "Alerts published to real-time consumers.");
        IngestedRecords = _meter.CreateCounter<long>("nasa_ingested_records_total", description: "Records processed by outcome (created/revised/unchanged).");
        BudgetRejections = _meter.CreateCounter<long>("nasa_budget_rejections_total", description: "Calls refused locally because the NASA request budget was exhausted.");
        OutboxPublished = _meter.CreateCounter<long>("outbox_messages_published_total", description: "Outbox messages dispatched to the bus.");
    }

    public Histogram<double> IngestDuration { get; }
    public Counter<long> RateLimitHits { get; }
    public Counter<long> AlertsEmitted { get; }
    public Counter<long> IngestedRecords { get; }
    public Counter<long> OutboxPublished { get; }
    public Counter<long> BudgetRejections { get; }

    public void Dispose() => _meter.Dispose();
}
