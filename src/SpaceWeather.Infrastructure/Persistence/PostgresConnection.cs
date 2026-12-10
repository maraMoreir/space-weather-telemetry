using Microsoft.Extensions.Configuration;
using Npgsql;

namespace SpaceWeather.Infrastructure.Persistence;

/// <summary>
/// Resolves the PostgreSQL connection string. Hosted providers (Neon CLI's <c>neon deploy</c>, Render, Heroku-style
/// platforms) hand out a <c>DATABASE_URL</c> in URI form (<c>postgresql://user:pass@host/db?sslmode=require</c>),
/// which Npgsql does not parse, so it is converted here. Precedence:
/// <c>DATABASE_URL_UNPOOLED</c> → <c>DATABASE_URL</c> → <c>ConnectionStrings:SpaceWeather</c>.
/// The direct (unpooled) endpoint is preferred because ingestion holds session-level advisory locks,
/// which a transaction-mode pooler (PgBouncer) does not support.
/// </summary>
public static class PostgresConnection
{
    public static string Resolve(IConfiguration config)
    {
        var url = NonEmpty(config["DATABASE_URL_UNPOOLED"]) ?? NonEmpty(config["DATABASE_URL"]);
        if (url is not null) return FromUrl(url);

        // ConnectionStrings:SpaceWeather may also hold a postgresql:// URI (e.g. pasted from the Neon console).
        return (NonEmpty(config.GetConnectionString("SpaceWeather")) is { } cs ? FromUrl(cs) : null)
            ?? throw new InvalidOperationException(
                "PostgreSQL is not configured: set DATABASE_URL (postgresql://...) or ConnectionStrings:SpaceWeather.");
    }

    /// <summary>Converts a postgres:// or postgresql:// URI to an Npgsql connection string; anything else is returned as is.</summary>
    public static string FromUrl(string value)
    {
        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return value;

        var uri = new Uri(value);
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
            var kv = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(kv[0]).ToLowerInvariant();
            var val = kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
            switch (key)
            {
                case "sslmode":
                    builder.SslMode = val.ToLowerInvariant() switch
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
                    builder.ChannelBinding = val.Equals("require", StringComparison.OrdinalIgnoreCase) ? ChannelBinding.Require : ChannelBinding.Prefer;
                    break;
                case "application_name":
                    builder.ApplicationName = val;
                    break;
                // other libpq options (e.g. options=endpoint%3D...) are not needed with SNI-capable Npgsql
            }
        }

        // Close idle connections quickly so a serverless Postgres can scale to zero between cycles.
        builder.ConnectionIdleLifetime = 60;
        return builder.ConnectionString;
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
