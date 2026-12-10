using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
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
builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var consoleExporter = builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter");
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("space-weather-telemetry", serviceVersion: "1.0.0"))
    .WithTracing(tracing =>
    {
        tracing.AddSource(SpaceWeatherTelemetry.ActivitySourceName, "Microsoft.AspNetCore", "System.Net.Http", "Npgsql");
        if (otlpEndpoint is not null) tracing.AddOtlpExporter();
        if (consoleExporter) tracing.AddConsoleExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(SpaceWeatherTelemetry.MeterName,
            "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Http.Connections",
            "System.Net.Http", "System.Runtime");
        if (otlpEndpoint is not null) metrics.AddOtlpExporter();
        if (consoleExporter) metrics.AddConsoleExporter();
    });

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
        await scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>().Database.MigrateAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = staticFile =>
    {
        if (Path.GetExtension(staticFile.File.Name).ToLowerInvariant() is ".html" or ".js" or ".css")
            staticFile.Context.Response.Headers.CacheControl = "no-cache";
    },
});
app.UseCors(CorsSettings.PolicyName);
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapClientConfig();
app.MapSpaceWeatherApi();
app.MapHub<SpaceWeatherHub>(SpaceWeatherHub.Path).RequireAuthorization(Policies.Read);
app.MapHealthChecks("/health").ShortCircuit();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).ShortCircuit();

app.Run();

public partial class Program;
