using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;

namespace SpaceWeather.Infrastructure.Nasa;

/// <summary>Appends api_key from configuration to every request (keeps the secret out of call sites).</summary>
public sealed class NasaApiKeyHandler(IOptionsMonitor<NasaOptions> options) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var key = options.CurrentValue.ApiKey;
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Nasa:ApiKey is not configured (set NASA__APIKEY or user-secrets; DEMO_KEY for dev).");

        var uri = request.RequestUri!;
        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        request.RequestUri = new Uri(uri + separator + "api_key=" + Uri.EscapeDataString(key));
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Runs per attempt (inside the resilience pipeline, so retries are counted too): enforces the local request budget,
/// counts 429s and tracks the remaining quota reported by api.nasa.gov.
/// </summary>
public sealed class RateLimitObserverHandler(SpaceWeatherTelemetry telemetry, NasaRequestBudget budget, ILogger<RateLimitObserverHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var endpoint = request.RequestUri?.AbsolutePath ?? "unknown";
        budget.Reserve(endpoint);
        var response = await base.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            telemetry.RateLimitHits.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
            logger.LogWarning("NASA rate limit hit on {Endpoint}; Retry-After={RetryAfter}", endpoint, response.Headers.RetryAfter);
        }
        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) &&
            int.TryParse(values.FirstOrDefault(), out var remaining))
        {
            budget.Observe(remaining);
            if (remaining is > 0 and < 10) logger.LogWarning("NASA API quota low: {Remaining} requests remaining", remaining);
        }
        return response;
    }
}
