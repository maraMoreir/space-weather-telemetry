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

public sealed class SecurityOptions
{
    public const string Section = "Security";

    public bool RequireAuthForRead { get; set; }

    public DashboardOidcOptions Dashboard { get; set; } = new();
}

public sealed class DashboardOidcOptions
{
    public string? Authority { get; set; }
    public string ClientId { get; set; } = "swt-dashboard";
    public string Scope { get; set; } = "openid profile";

    public string? Audience { get; set; }
}

public sealed class CorsSettings
{
    public const string Section = "Cors";
    public const string PolicyName = "dashboard";

    public string[] AllowedOrigins { get; set; } = [];
    public int PreflightMaxAgeSeconds { get; set; } = 600;
}

/// <summary>
/// Converte os papéis de cada provedor (Keycloak <c>realm_access</c>, Auth0 <c>.../roles</c>) em <see cref="ClaimTypes.Role"/>.
/// </summary>
public sealed class RoleClaimsTransformation : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity) return Task.FromResult(principal);

        var roles = identity.Claims
            .Where(claim => claim.Type is "roles" or "role" || claim.Type.EndsWith("/roles", StringComparison.Ordinal))
            .Select(claim => claim.Value)
            .ToList();
        if (identity.FindFirst("realm_access") is { } realmAccess)
        {
            try
            {
                using var document = JsonDocument.Parse(realmAccess.Value);
                if (document.RootElement.TryGetProperty("roles", out var realmRoles) && realmRoles.ValueKind == JsonValueKind.Array)
                    roles.AddRange(realmRoles.EnumerateArray().Select(role => role.GetString()).OfType<string>());
            }
            catch (JsonException)
            {
            }
        }

        foreach (var role in roles.Distinct(StringComparer.Ordinal))
            if (!identity.HasClaim(ClaimTypes.Role, role)) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return Task.FromResult(principal);
    }
}

public static class SecurityExtensions
{
    public static IServiceCollection AddSpaceWeatherSecurity(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.Section));
        var security = configuration.GetSection(SecurityOptions.Section).Get<SecurityOptions>() ?? new SecurityOptions();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwt =>
            {
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.NameClaimType = "preferred_username";
                jwt.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
                jwt.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
                jwt.RequireHttpsMetadata = !environment.IsDevelopment();
                jwt.Events = new JwtBearerEvents
                {
                    OnMessageReceived = messageContext =>
                    {
                        var token = messageContext.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && messageContext.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                            messageContext.Token = token;
                        return Task.CompletedTask;
                    },
                };
            });
        services.AddTransient<IClaimsTransformation, RoleClaimsTransformation>();

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Operate, policy => policy.RequireAuthenticatedUser().RequireRole(Roles.Operator))
            .AddPolicy(Policies.Read, policy =>
            {
                if (security.RequireAuthForRead) policy.RequireAuthenticatedUser().RequireRole(Roles.Viewer, Roles.Operator);
                else policy.RequireAssertion(_ => true);
            });

        var cors = configuration.GetSection(CorsSettings.Section).Get<CorsSettings>() ?? new CorsSettings();
        services.AddCors(corsOptions => corsOptions.AddPolicy(CorsSettings.PolicyName, policy =>
        {
            var origins = cors.AllowedOrigins
                .Where(origin => !string.IsNullOrWhiteSpace(origin))
                .Select(origin => origin.Trim().TrimEnd('/'))
                .ToArray();
            if (origins.Length == 0) return;
            policy.WithOrigins(origins)
             .WithMethods("GET", "POST")
             .WithHeaders("Authorization", "Content-Type", "X-Requested-With", "X-SignalR-User-Agent")
             .SetPreflightMaxAge(TimeSpan.FromSeconds(cors.PreflightMaxAgeSeconds));
        }));
        return services;
    }

    public static IEndpointRouteBuilder MapClientConfig(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/client-config", (IOptions<SecurityOptions> securityOptions) => TypedResults.Ok(new
            {
                auth = new
                {
                    authority = securityOptions.Value.Dashboard.Authority,
                    clientId = securityOptions.Value.Dashboard.ClientId,
                    scope = securityOptions.Value.Dashboard.Scope,
                    audience = securityOptions.Value.Dashboard.Audience,
                    requireAuthForRead = securityOptions.Value.RequireAuthForRead,
                },
            }))
            .AllowAnonymous()
            .WithTags("Space Weather")
            .WithSummary("Public bootstrap configuration for the dashboard (OIDC authority and client id).");
        return app;
    }
}
