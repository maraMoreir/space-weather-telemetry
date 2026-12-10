using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Options;

namespace SpaceWeather.Infrastructure.Nasa;

public sealed class NasaApiKeyHandler(IOptionsMonitor<NasaOptions> options) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var apiKey = options.CurrentValue.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Nasa:ApiKey is not configured (set NASA__APIKEY or user-secrets; DEMO_KEY for dev).");

        var uri = request.RequestUri!;
        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        request.RequestUri = new Uri(uri + separator + "api_key=" + Uri.EscapeDataString(apiKey));
        return base.SendAsync(request, cancellationToken);
    }
}

public sealed class NasaQuotaHandler(SpaceWeatherTelemetry telemetry, NasaRequestBudget budget, ILogger<NasaQuotaHandler> logger) : DelegatingHandler
{
    private const int LowQuotaWarningThreshold = 10;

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
        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remainingHeader) &&
            int.TryParse(remainingHeader.FirstOrDefault(), out var remaining))
        {
            budget.ApplyRemainingQuota(remaining);
            if (remaining is > 0 and < LowQuotaWarningThreshold) logger.LogWarning("NASA API quota low: {Remaining} requests remaining", remaining);
        }
        return response;
    }
}
