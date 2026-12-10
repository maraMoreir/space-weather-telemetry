using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace SpaceWeather.Infrastructure.Coordination;

/// <summary>Cluster-wide mutual exclusion so only one API instance runs a given ingestion cycle.</summary>
public interface IDistributedLock
{
    /// <returns>A handle to dispose when done, or null if another instance holds the lock.</returns>
    Task<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct);
}

/// <summary>PostgreSQL session-level advisory lock held on a dedicated connection for the duration of the cycle.</summary>
public sealed class PostgresAdvisoryLock(IConfiguration config, ILogger<PostgresAdvisoryLock> logger) : IDistributedLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(SpaceWeather.Infrastructure.Persistence.PostgresConnection.Resolve(config));
        await connection.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
        cmd.Parameters.AddWithValue("key", KeyFor(name));
        if (await cmd.ExecuteScalarAsync(ct) is true) return new Handle(connection, KeyFor(name));

        logger.LogInformation("Lock {Lock} held by another instance; skipping cycle", name);
        await connection.DisposeAsync();
        return null;
    }

    /// <summary>Stable 64-bit key (FNV-1a) derived from the lock name.</summary>
    internal static long KeyFor(string name)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in name) hash = (hash ^ c) * 1099511628211UL;
        return unchecked((long)hash);
    }

    private sealed class Handle(NpgsqlConnection connection, long key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
                cmd.Parameters.AddWithValue("key", key);
                await cmd.ExecuteScalarAsync();
            }
            finally
            {
                await connection.DisposeAsync(); // closing the session also releases the lock
            }
        }
    }
}

/// <summary>Single-process fallback (tests / single instance).</summary>
public sealed class InProcessLock : IDistributedLock
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public Task<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        return Task.FromResult<IAsyncDisposable?>(gate.Wait(0) ? new Release(gate) : null);
    }

    private sealed class Release(SemaphoreSlim gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}
