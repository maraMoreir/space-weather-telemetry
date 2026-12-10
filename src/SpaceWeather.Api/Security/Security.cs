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

public sealed class RoleClaimsTransformation : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity) return Task.FromResult(principal);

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

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters.NameClaimType = "preferred_username";
                o.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
                o.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
                o.RequireHttpsMetadata = !env.IsDevelopment();
                o.Events = new JwtBearerEvents
                {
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

        var cors = config.GetSection(CorsSettings.Section).Get<CorsSettings>() ?? new CorsSettings();
        services.AddCors(o => o.AddPolicy(CorsSettings.PolicyName, p =>
        {
            var origins = cors.AllowedOrigins.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim().TrimEnd('/')).ToArray();
            if (origins.Length == 0) return;
            p.WithOrigins(origins)
             .WithMethods("GET", "POST")
             .WithHeaders("Authorization", "Content-Type", "X-Requested-With", "X-SignalR-User-Agent")
             .SetPreflightMaxAge(TimeSpan.FromSeconds(cors.PreflightMaxAgeSeconds));
        }));
        return services;
    }

    public static IEndpointRouteBuilder MapClientConfig(this IEndpointRouteBuilder app)
    {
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
