namespace SpaceWeather.Infrastructure.Options;

public sealed class NasaOptions
{
    public const string Section = "Nasa";

    public Uri BaseUrl { get; set; } = new("https://api.nasa.gov/");

    public Uri DonkiBaseUrl { get; set; } = new("https://ccmc.gsfc.nasa.gov/DONKI-API/");

    public string ApiKey { get; set; } = string.Empty;

    public int AttemptTimeoutSeconds { get; set; } = 20;
    public int TotalTimeoutSeconds { get; set; } = 90;
    public int MaxRetryAttempts { get; set; } = 3;
    public int CircuitBreakDurationSeconds { get; set; } = 120;

    public NasaBudgetOptions Budget { get; set; } = new();
}

public sealed class NasaBudgetOptions
{
    public int? MaxRequestsPerHour { get; set; }
    public int? MaxRequestsPerDay { get; set; }
}

public sealed class IngestionOptions
{
    public const string Section = "Ingestion";

    public DonkiIngestionOptions Donki { get; set; } = new();
    public NeoWsIngestionOptions NeoWs { get; set; } = new();
}

public sealed class DonkiIngestionOptions
{
    public bool Enabled { get; set; } = true;
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(30);
    public TimeSpan StartupDelay { get; set; } = TimeSpan.FromSeconds(5);
    public int InitialLookbackDays { get; set; } = 14;
    public int OverlapDays { get; set; } = 3;
    public int MaxWindowDays { get; set; } = 30;
}

public sealed class NeoWsIngestionOptions
{
    public bool Enabled { get; set; } = true;
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(3);
    public TimeSpan StartupDelay { get; set; } = TimeSpan.FromSeconds(15);
    public int LookAheadDays { get; set; } = 7;
    public int OverlapDays { get; set; } = 1;
    public int MaxLookupsPerRun { get; set; } = 3;
}

public sealed class OutboxOptions
{
    public const string Section = "Outbox";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);
    public int BatchSize { get; set; } = 50;
    public int MaxAttempts { get; set; } = 10;
}

public enum MessagingTransport
{
    InProcess,
    RabbitMq,
}

public sealed class MessagingOptions
{
    public const string Section = "Messaging";

    public MessagingTransport Transport { get; set; } = MessagingTransport.InProcess;
    public RabbitMqOptions RabbitMq { get; set; } = new();
}

public sealed class RabbitMqOptions
{
    public Uri Uri { get; set; } = new("amqp://guest:guest@localhost:5672/");
    public string Exchange { get; set; } = "space-weather.events";
}
