using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SpaceWeather.Infrastructure.Persistence;

public static class PostgresConnection
{
    public static string Resolve(IConfiguration configuration)
    {
        var url = NonEmpty(configuration["DATABASE_URL_UNPOOLED"]) ?? NonEmpty(configuration["DATABASE_URL"]);
        if (url is not null) return FromUrl(url);

        return (NonEmpty(configuration.GetConnectionString("SpaceWeather")) is { } connectionString ? FromUrl(connectionString) : null)
            ?? throw new InvalidOperationException(
                "PostgreSQL is not configured: set DATABASE_URL (postgresql://...) or ConnectionStrings:SpaceWeather.");
    }

    public static string FromUrl(string connectionStringOrUrl)
    {
        if (!connectionStringOrUrl.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !connectionStringOrUrl.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return connectionStringOrUrl;

        var uri = new Uri(connectionStringOrUrl);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            SslMode = SslMode.Prefer,
        };

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var keyAndValue = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(keyAndValue[0]).ToLowerInvariant();
            var value = keyAndValue.Length > 1 ? Uri.UnescapeDataString(keyAndValue[1]) : "";
            switch (key)
            {
                case "sslmode":
                    builder.SslMode = value.ToLowerInvariant() switch
                    {
                        "disable" => SslMode.Disable,
                        "allow" => SslMode.Allow,
                        "prefer" => SslMode.Prefer,
                        "verify-ca" => SslMode.VerifyCA,
                        "verify-full" => SslMode.VerifyFull,
                        _ => SslMode.Require,
                    };
                    break;
                case "channel_binding":
                    builder.ChannelBinding = value.Equals("require", StringComparison.OrdinalIgnoreCase) ? ChannelBinding.Require : ChannelBinding.Prefer;
                    break;
                case "application_name":
                    builder.ApplicationName = value;
                    break;
            }
        }

        builder.ConnectionIdleLifetime = 60;
        return builder.ConnectionString;
    }

    private static string? NonEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
