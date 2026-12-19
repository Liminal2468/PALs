using System.Threading.RateLimiting;

namespace Palsys.Server.Data;

public sealed record ChatMessageQueueResult<T>(bool Accepted, T? Result);

public sealed class ChatMessageSendQueue : IDisposable
{
    public const int MessagesPerSecond = 5;
    public const int MaximumQueuedPerAccount = 50;
    private static readonly TimeSpan DispatchInterval = TimeSpan.FromSeconds(1d / MessagesPerSecond);

    private readonly PartitionedRateLimiter<long> limiter =
        PartitionedRateLimiter.Create<long, long>(accountId =>
            RateLimitPartition.GetConcurrencyLimiter(
                accountId,
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = 1,
                    QueueLimit = MaximumQueuedPerAccount,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                }));

    public async Task<ChatMessageQueueResult<T>> EnqueueAsync<T>(
        long accountId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        using var lease = await limiter.AcquireAsync(accountId, 1, cancellationToken);
        if (!lease.IsAcquired) return new(false, default);

        try
        {
            return new(true, await action(cancellationToken));
        }
        finally
        {
            await Task.Delay(DispatchInterval, CancellationToken.None);
        }
    }

    public void Dispose() => limiter.Dispose();
}
