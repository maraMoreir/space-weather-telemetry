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

/// <summary>Runs per attempt (inside the resilience pipeline): counts 429s and logs remaining quota.</summary>
public sealed class RateLimitObserverHandler(SpaceWeatherTelemetry telemetry, ILogger<RateLimitObserverHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var endpoint = request.RequestUri?.AbsolutePath ?? "unknown";

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            telemetry.RateLimitHits.Add(1, new KeyValuePair<string, object?>("endpoint", endpoint));
            logger.LogWarning("NASA rate limit hit on {Endpoint}; Retry-After={RetryAfter}", endpoint, response.Headers.RetryAfter);
        }
        else if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) &&
                 int.TryParse(values.FirstOrDefault(), out var remaining) && remaining < 10)
        {
            logger.LogWarning("NASA API quota low: {Remaining} requests remaining this hour", remaining);
        }
        return response;
    }
}
