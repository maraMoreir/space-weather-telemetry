using System.Threading.Channels;

namespace SpaceWeather.Infrastructure.Messaging;

/// <summary>
/// In-process "there is new outbox work" signal. SaveChanges raises it after committing outbox rows, so the dispatcher
/// relays immediately instead of polling the database every second. That lets a serverless Postgres (e.g. Neon) scale
/// to zero between ingestion cycles; the dispatcher still polls on <c>Outbox:PollInterval</c> as a safety net
/// (rows written by other instances, retries).
/// </summary>
public sealed class OutboxSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public void Notify() => _channel.Writer.TryWrite(true);

    /// <summary>Waits until notified or until <paramref name="timeout"/> elapses.</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await _channel.Reader.ReadAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // poll interval elapsed
        }
    }
}
