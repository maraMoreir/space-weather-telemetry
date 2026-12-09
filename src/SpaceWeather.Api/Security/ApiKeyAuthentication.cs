using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace SpaceWeather.Api.Security;

public sealed class ApiKeyEntry
{
    public string Name { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string[] Roles { get; set; } = [];
}

public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>When true, read endpoints and the SignalR hub require a key with the viewer (or operator) role.</summary>
    public bool RequireKeyForRead { get; set; }

    /// <summary>Keys come from configuration (env SECURITY__APIKEYS__0__KEY, user-secrets, vault) — never from code.</summary>
    public List<ApiKeyEntry> ApiKeys { get; set; } = [];
}

public static class Roles
{
    public const string Viewer = "viewer";
    public const string Operator = "operator";
}

public static class Policies
{
    public const string Read = "read";
    public const string Operate = "operate";
}

/// <summary>
/// API-key authentication: header <c>X-Api-Key</c>, or <c>access_token</c> query string (SignalR WebSockets cannot set headers).
/// Keys are compared in constant time.
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptionsMonitor<SecurityOptions> security) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? presented = Request.Headers[HeaderName];
        if (string.IsNullOrEmpty(presented) && Request.Path.StartsWithSegments("/hubs"))
            presented = Request.Query["access_token"];
        if (string.IsNullOrEmpty(presented)) return Task.FromResult(AuthenticateResult.NoResult());

        var presentedBytes = Encoding.UTF8.GetBytes(presented);
        foreach (var entry in security.CurrentValue.ApiKeys)
        {
            if (string.IsNullOrEmpty(entry.Key)) continue;
            if (!CryptographicOperations.FixedTimeEquals(presentedBytes, Encoding.UTF8.GetBytes(entry.Key))) continue;

            var claims = new List<Claim> { new(ClaimTypes.Name, entry.Name) };
            claims.AddRange(entry.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
        }
        return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
    }
}

public static class SecurityExtensions
{
    public static IServiceCollection AddSpaceWeatherSecurity(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<SecurityOptions>(config.GetSection(SecurityOptions.Section));
        var requireRead = config.GetSection(SecurityOptions.Section).Get<SecurityOptions>()?.RequireKeyForRead ?? false;

        services.AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null);

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Operate, p => p.RequireRole(Roles.Operator))
            .AddPolicy(Policies.Read, p =>
            {
                if (requireRead) p.RequireRole(Roles.Viewer, Roles.Operator);
                else p.RequireAssertion(_ => true);
            });
        return services;
    }
}
