using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using SpaceWeather.Domain.Alerts;
using SpaceWeather.Domain.ValueObjects;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Tests;

/// <summary>Runs the real API pipeline (auth, policies, CORS) against SQLite, with locally signed test JWTs.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "https://idp.test/realms/space-weather";
    public const string Audience = "swt-api";
    public const string AllowedOrigin = "https://dashboard.example.com";
    public static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("test-signing-key-test-signing-key-0123456789"));

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public bool RequireAuthForRead { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:SpaceWeather", "Host=unused");
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("Nasa:ApiKey", "test");
        builder.UseSetting("Ingestion:Donki:Enabled", "false");
        builder.UseSetting("Ingestion:NeoWs:Enabled", "false");
        builder.UseSetting("Cors:AllowedOrigins:0", AllowedOrigin);
        builder.UseSetting("Security:RequireAuthForRead", RequireAuthForRead ? "true" : "false");
        builder.UseSetting("Security:Dashboard:Authority", Issuer);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<SpaceWeatherDbContext>>();
            services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<SpaceWeatherDbContext>>();
            services.RemoveAll<SpaceWeatherDbContext>();
            services.AddDbContext<SpaceWeatherDbContext>(o => o.UseSqlite(_connection));
            // These tests cover HTTP security only; the outbox relay would share the single in-memory SQLite connection.
            var relay = services.Single(d => d.ImplementationType == typeof(SpaceWeather.Infrastructure.Messaging.OutboxDispatcher));
            services.Remove(relay);

            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.Authority = null;
                o.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer }; // no metadata download
                o.TokenValidationParameters.ValidIssuer = Issuer;
                o.TokenValidationParameters.ValidAudience = Audience;
                o.TokenValidationParameters.IssuerSigningKey = Key;
            });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>().Database.EnsureCreated();
        return host;
    }

    public static string Token(string user, string[]? roles = null, string? realmAccessRoles = null, string audience = Audience, SecurityKey? key = null,
        Dictionary<string, object>? extraClaims = null)
    {
        var claims = extraClaims ?? new Dictionary<string, object> { ["preferred_username"] = user, ["sub"] = Guid.NewGuid().ToString() };
        if (roles is not null) claims["roles"] = roles;
        if (realmAccessRoles is not null) claims["realm_access"] = new Dictionary<string, object> { ["roles"] = new[] { realmAccessRoles } };
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(key ?? Key, SecurityAlgorithms.HmacSha256),
        });
    }

    public async Task<Guid> SeedAlertAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>();
        var alert = SpaceWeatherAlert.Raise(AlertCategory.SolarFlare, RiskLevel.High, "t", "m", "FLR-1", "test", [], DateTime.UtcNow);
        db.Alerts.Add(alert);
        await db.SaveChangesAsync();
        return alert.Id;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}

public sealed class ApiSecurityTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public ApiSecurityTests(ApiFactory factory) => _factory = factory;

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Liveness_endpoint_does_not_need_the_database()
    {
        var response = await Client().GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Reads_are_public_by_default()
    {
        var response = await Client().GetAsync("/api/v1/alerts");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Client_config_exposes_only_public_oidc_settings()
    {
        var json = await Client().GetStringAsync("/api/v1/client-config");
        Assert.Contains(ApiFactory.Issuer, json);
        Assert.Contains("swt-dashboard", json);
    }

    [Fact]
    public async Task Acknowledge_requires_authentication()
    {
        var id = await _factory.SeedAlertAsync();
        var response = await Client().PostAsync($"/api/v1/alerts/{id}/acknowledge", null);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Acknowledge_forbidden_for_viewer()
    {
        var id = await _factory.SeedAlertAsync();
        var response = await Client(ApiFactory.Token("visitante", ["viewer"])).PostAsync($"/api/v1/alerts/{id}/acknowledge", null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Acknowledge_allowed_for_operator_and_records_user_from_token()
    {
        var id = await _factory.SeedAlertAsync();
        var response = await Client(ApiFactory.Token("operadora", ["operator"])).PostAsync($"/api/v1/alerts/{id}/acknowledge", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"acknowledgedBy\":\"operadora\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Keycloak_realm_access_roles_are_understood()
    {
        var id = await _factory.SeedAlertAsync();
        var response = await Client(ApiFactory.Token("kc-user", realmAccessRoles: "operator")).PostAsync($"/api/v1/alerts/{id}/acknowledge", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Auth0_namespaced_roles_and_name_are_understood()
    {
        var id = await _factory.SeedAlertAsync();
        var token = ApiFactory.Token("ignored", extraClaims: new()
        {
            ["sub"] = "auth0|abc123",
            ["https://swt.app/roles"] = new[] { "operator" },
            ["https://swt.app/name"] = "silmara@example.com",
        });
        var response = await Client(token).PostAsync($"/api/v1/alerts/{id}/acknowledge", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"acknowledgedBy\":\"silmara@example.com\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Tokens_with_wrong_audience_or_signature_are_rejected()
    {
        var id = await _factory.SeedAlertAsync();
        var wrongAudience = ApiFactory.Token("x", ["operator"], audience: "other-api");
        var wrongKey = ApiFactory.Token("x", ["operator"], key: new SymmetricSecurityKey(Encoding.UTF8.GetBytes("another-key-another-key-another-key-0123")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(wrongAudience).PostAsync($"/api/v1/alerts/{id}/acknowledge", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(wrongKey).PostAsync($"/api/v1/alerts/{id}/acknowledge", null)).StatusCode);
    }

    [Fact]
    public async Task Cors_preflight_allows_only_configured_origins()
    {
        async Task<HttpResponseMessage> Preflight(string origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/alerts/00000000-0000-0000-0000-000000000000/acknowledge");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "authorization");
            return await Client().SendAsync(request);
        }

        var allowed = await Preflight(ApiFactory.AllowedOrigin);
        Assert.Equal(ApiFactory.AllowedOrigin, allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(allowed.Headers.Contains("Access-Control-Allow-Credentials"));

        var denied = await Preflight("https://evil.example.org");
        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));
    }
}

public sealed class ProtectedReadFactory : IDisposable
{
    public ApiFactory Factory { get; } = new() { RequireAuthForRead = true };
    public void Dispose() => Factory.Dispose();
}

public sealed class ProtectedReadTests(ProtectedReadFactory fixture) : IClassFixture<ProtectedReadFactory>
{
    [Fact]
    public async Task When_enabled_reads_and_hub_require_viewer_or_operator()
    {
        var anonymous = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/alerts")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/hubs/space-weather/negotiate?negotiateVersion=1", null)).StatusCode);

        var noRole = fixture.Factory.CreateClient();
        noRole.DefaultRequestHeaders.Authorization = new("Bearer", ApiFactory.Token("nobody", []));
        Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync("/api/v1/alerts")).StatusCode);

        var viewer = fixture.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await viewer.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/alerts")
        {
            Headers = { Authorization = new("Bearer", ApiFactory.Token("visitante", ["viewer"])) },
        })).StatusCode);

        // SignalR passes the token in the query string; accepted only on /hubs.
        var hubToken = ApiFactory.Token("visitante", ["viewer"]);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync($"/hubs/space-weather/negotiate?negotiateVersion=1&access_token={hubToken}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/alerts?access_token={hubToken}")).StatusCode);

        // client-config stays public so the dashboard can start the login.
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/v1/client-config")).StatusCode);
    }
}
