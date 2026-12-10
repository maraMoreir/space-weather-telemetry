using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;

namespace SpaceWeather.Api.Security;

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

/// <summary>Bound from "Security".</summary>
public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>When true, the REST API and the SignalR hub require an authenticated user with the viewer or operator role.</summary>
    public bool RequireAuthForRead { get; set; }

    /// <summary>Public settings the browser dashboard needs to start the OIDC Authorization Code + PKCE flow.</summary>
    public DashboardOidcOptions Dashboard { get; set; } = new();
}

public sealed class DashboardOidcOptions
{
    /// <summary>OIDC issuer used by the dashboard (e.g. https://idp.example.com/realms/space-weather). Empty = no sign-in button.</summary>
    public string? Authority { get; set; }
    public string ClientId { get; set; } = "swt-dashboard";
    public string Scope { get; set; } = "openid profile";

    /// <summary>API audience sent on the authorize request. Needed by Auth0 to issue a JWT access token (e.g. swt-api); leave empty for Keycloak.</summary>
    public string? Audience { get; set; }
}

/// <summary>Bound from "Cors". Only listed origins may call the API/hub from a browser (e.g. the dashboard on a CDN).</summary>
public sealed class CorsSettings
{
    public const string Section = "Cors";
    public const string PolicyName = "dashboard";

    public string[] AllowedOrigins { get; set; } = [];
    public int PreflightMaxAgeSeconds { get; set; } = 600;
}

/// <summary>
/// Normalises role claims from common identity providers into <see cref="ClaimTypes.Role"/>:
/// "roles" (Keycloak mapper, Entra ID app roles), "role" (dotnet user-jwts) and Keycloak's nested "realm_access.roles".
/// </summary>
public sealed class RoleClaimsTransformation : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity) return Task.FromResult(principal);

        // "roles"/"role" plus namespaced custom claims such as "https://swt.app/roles" (Auth0 Actions require a URL namespace).
        var roles = identity.Claims
            .Where(c => c.Type is "roles" or "role" || c.Type.EndsWith("/roles", StringComparison.Ordinal))
            .Select(c => c.Value)
            .ToList();
        if (identity.FindFirst("realm_access") is { } realmAccess)
        {
            try
            {
                using var doc = JsonDocument.Parse(realmAccess.Value);
                if (doc.RootElement.TryGetProperty("roles", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    roles.AddRange(arr.EnumerateArray().Select(r => r.GetString()).OfType<string>());
            }
            catch (JsonException)
            {
                // ignore a malformed claim; the user simply gets no roles from it
            }
        }

        foreach (var role in roles.Distinct(StringComparer.Ordinal))
            if (!identity.HasClaim(ClaimTypes.Role, role)) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return Task.FromResult(principal);
    }
}

public static class SecurityExtensions
{
    public static IServiceCollection AddSpaceWeatherSecurity(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        services.Configure<SecurityOptions>(config.GetSection(SecurityOptions.Section));
        var security = config.GetSection(SecurityOptions.Section).Get<SecurityOptions>() ?? new SecurityOptions();

        // JWT Bearer. Authority, ValidAudiences, ValidIssuers and the development SigningKeys written by `dotnet user-jwts`
        // are bound by ASP.NET Core from "Authentication:Schemes:Bearer": no secret lives in code.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false; // keep the IdP's claim names (sub, preferred_username, roles...)
                o.TokenValidationParameters.NameClaimType = "preferred_username";
                o.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
                o.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
                o.RequireHttpsMetadata = !env.IsDevelopment();
                o.Events = new JwtBearerEvents
                {
                    // Browsers cannot set headers on WebSockets/SSE, so SignalR sends the token as access_token.
                    // It is accepted only on the hub path, never on the REST API.
                    OnMessageReceived = ctx =>
                    {
                        var token = ctx.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                            ctx.Token = token;
                        return Task.CompletedTask;
                    },
                };
            });
        services.AddTransient<IClaimsTransformation, RoleClaimsTransformation>();

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Operate, p => p.RequireAuthenticatedUser().RequireRole(Roles.Operator))
            .AddPolicy(Policies.Read, p =>
            {
                if (security.RequireAuthForRead) p.RequireAuthenticatedUser().RequireRole(Roles.Viewer, Roles.Operator);
                else p.RequireAssertion(_ => true);
            });

        // CORS: explicit allow-list, no wildcard. Auth uses bearer tokens (not cookies), so credentials are not allowed.
        var cors = config.GetSection(CorsSettings.Section).Get<CorsSettings>() ?? new CorsSettings();
        services.AddCors(o => o.AddPolicy(CorsSettings.PolicyName, p =>
        {
            // Blank entries (e.g. an env var left empty until the dashboard URL exists) are ignored; trailing slashes trimmed.
            var origins = cors.AllowedOrigins.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim().TrimEnd('/')).ToArray();
            if (origins.Length == 0) return; // same-origin only
            p.WithOrigins(origins)
             .WithMethods("GET", "POST")
             .WithHeaders("Authorization", "Content-Type", "X-Requested-With", "X-SignalR-User-Agent")
             .SetPreflightMaxAge(TimeSpan.FromSeconds(cors.PreflightMaxAgeSeconds));
        }));
        return services;
    }

    public static IEndpointRouteBuilder MapClientConfig(this IEndpointRouteBuilder app)
    {
        // Public, non-secret bootstrap data for the dashboard (works when the dashboard is hosted on another origin too).
        app.MapGet("/api/v1/client-config", (IOptions<SecurityOptions> o) => TypedResults.Ok(new
            {
                auth = new
                {
                    authority = o.Value.Dashboard.Authority,
                    clientId = o.Value.Dashboard.ClientId,
                    scope = o.Value.Dashboard.Scope,
                    audience = o.Value.Dashboard.Audience,
                    requireAuthForRead = o.Value.RequireAuthForRead,
                },
            }))
            .AllowAnonymous()
            .WithTags("Space Weather")
            .WithSummary("Public bootstrap configuration for the dashboard (OIDC authority and client id).");
        return app;
    }
}
