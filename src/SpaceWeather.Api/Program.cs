using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SpaceWeather.Api.Endpoints;
using SpaceWeather.Api.Realtime;
using SpaceWeather.Api.Security;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Infrastructure;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSpaceWeatherInfrastructure(builder.Configuration);
builder.Services.AddSingleton<IRealtimeNotifier, SignalRRealtimeNotifier>();
builder.Services.AddSignalR();
builder.Services.AddSpaceWeatherSecurity(builder.Configuration, builder.Environment);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<SpaceWeatherDbContext>("database", tags: ["ready"]);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

// OpenTelemetry. ASP.NET Core 11 and HttpClient emit traces/metrics natively, so no instrumentation packages are needed:
// we subscribe to their ActivitySources/Meters plus our own. Export via OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set.
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var consoleExporter = builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter");
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("space-weather-telemetry", serviceVersion: "1.0.0"))
    .WithTracing(t =>
    {
        t.AddSource(SpaceWeatherTelemetry.ActivitySourceName, "Microsoft.AspNetCore", "System.Net.Http", "Npgsql");
        if (otlpEndpoint is not null) t.AddOtlpExporter();
        if (consoleExporter) t.AddConsoleExporter();
    })
    .WithMetrics(m =>
    {
        m.AddMeter(SpaceWeatherTelemetry.MeterName,
            "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Http.Connections",
            "System.Net.Http", "System.Runtime");
        if (otlpEndpoint is not null) m.AddOtlpExporter();
        if (consoleExporter) m.AddConsoleExporter();
    });

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    // Apply EF Core migrations (EF takes a database-level migration lock, so concurrent instances are safe).
    // Set Database:MigrateOnStartup=false to run migrations from the pipeline instead (dotnet ef database update / bundle).
    if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
        await scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // The dashboard has no build step: make browsers revalidate HTML/JS/CSS so a deploy (or git pull) shows up on reload.
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name.EndsWith(".html") || ctx.File.Name.EndsWith(".js") || ctx.File.Name.EndsWith(".css"))
            ctx.Context.Response.Headers.CacheControl = "no-cache";
    },
});
app.UseCors(CorsSettings.PolicyName);
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapClientConfig();
app.MapSpaceWeatherApi();
app.MapHub<SpaceWeatherHub>(SpaceWeatherHub.Path).RequireAuthorization(Policies.Read);
app.MapHealthChecks("/health").ShortCircuit(); // includes the database check
// Liveness without touching the database: for uptime pings, so a serverless Postgres can still scale to zero.
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false }).ShortCircuit();

app.Run();

public partial class Program;
