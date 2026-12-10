using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using SpaceWeather.Infrastructure.Persistence;

namespace SpaceWeather.Infrastructure.Coordination;

/// <summary>
/// Garante que só uma instância da API execute um ciclo por vez. Retorna <c>null</c> quando outra instância já tem o lock.
/// </summary>
public interface IDistributedLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(string lockKey, CancellationToken ct);
}

public sealed class PostgresAdvisoryLock(IConfiguration configuration, ILogger<PostgresAdvisoryLock> logger) : IDistributedLock
{
    public async Task<IAsyncDisposable?> TryAcquireAsync(string lockKey, CancellationToken ct)
    {
        var advisoryKey = KeyFor(lockKey);
        var connection = new NpgsqlConnection(PostgresConnection.Resolve(configuration));
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", advisoryKey);
            if (await command.ExecuteScalarAsync(ct) is true) return new AdvisoryLockHandle(connection, advisoryKey);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        logger.LogInformation("Lock {Lock} held by another instance; skipping cycle", lockKey);
        await connection.DisposeAsync();
        return null;
    }

    internal static long KeyFor(string lockKey)
    {
        var hash = 14695981039346656037UL;
        foreach (var character in lockKey) hash = (hash ^ character) * 1099511628211UL;
        return unchecked((long)hash);
    }

    private sealed class AdvisoryLockHandle(NpgsqlConnection connection, long advisoryKey) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
                command.Parameters.AddWithValue("key", advisoryKey);
                await command.ExecuteScalarAsync();
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}

public sealed class InProcessLock : IDistributedLock
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public Task<IAsyncDisposable?> TryAcquireAsync(string lockKey, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        return Task.FromResult<IAsyncDisposable?>(gate.Wait(0) ? new SemaphoreLockHandle(gate) : null);
    }

    private sealed class SemaphoreLockHandle(SemaphoreSlim gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}
