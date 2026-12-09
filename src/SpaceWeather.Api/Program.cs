using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SpaceWeather.Api.Endpoints;
using SpaceWeather.Api.Realtime;
using SpaceWeather.Application.Abstractions;
using SpaceWeather.Infrastructure;
using SpaceWeather.Infrastructure.Observability;
using SpaceWeather.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSpaceWeatherInfrastructure(builder.Configuration);
builder.Services.AddSingleton<IRealtimeNotifier, SignalRRealtimeNotifier>();
builder.Services.AddSignalR();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<SpaceWeatherDbContext>("database");
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

// OpenTelemetry: traces (ASP.NET Core, HttpClient, ingestion) + metrics (custom + runtime). Export via OTLP when configured.
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("space-weather-telemetry", serviceVersion: "1.0.0"))
    .WithTracing(t =>
    {
        t.AddSource(SpaceWeatherTelemetry.ActivitySourceName)
         .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
         .AddHttpClientInstrumentation();
        if (otlpEndpoint is not null) t.AddOtlpExporter();
        if (builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter")) t.AddConsoleExporter();
    })
    .WithMetrics(m =>
    {
        m.AddMeter(SpaceWeatherTelemetry.MeterName)
         .AddAspNetCoreInstrumentation()
         .AddHttpClientInstrumentation()
         .AddRuntimeInstrumentation();
        if (otlpEndpoint is not null) m.AddOtlpExporter();
        if (builder.Configuration.GetValue<bool>("Telemetry:ConsoleExporter")) m.AddConsoleExporter();
    });

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    // MVP: schema is created on startup. Switch to EF migrations before running multiple instances.
    await scope.ServiceProvider.GetRequiredService<SpaceWeatherDbContext>().Database.EnsureCreatedAsync();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();

if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapSpaceWeatherApi();
app.MapHub<SpaceWeatherHub>(SpaceWeatherHub.Path);
app.MapHealthChecks("/health");

app.Run();

public partial class Program;
