using System.Collections.Concurrent;
using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class ChatMessageSendQueueTests
{
    [Fact]
    public async Task QueuesMessagesInOrderPerAccountAndAllowsOtherAccounts()
    {
        using var queue = new ChatMessageSendQueue();
        var sent = new ConcurrentQueue<int>();

        var firstAccount = Enumerable.Range(0, 3)
            .Select(index => queue.EnqueueAsync(
                accountId: 42,
                _ =>
                {
                    sent.Enqueue(index);
                    return Task.FromResult(index);
                },
                CancellationToken.None))
            .ToArray();
        var secondAccount = queue.EnqueueAsync(
            accountId: 43,
            _ => Task.FromResult("independent"),
            CancellationToken.None);

        var results = await Task.WhenAll(firstAccount);
        var other = await secondAccount;

        Assert.All(results, result => Assert.True(result.Accepted));
        Assert.Equal([0, 1, 2], sent.ToArray());
        Assert.True(other.Accepted);
        Assert.Equal("independent", other.Result);
    }

    [Fact]
    public async Task RejectsOnlyAfterPerAccountQueueReachesCapacity()
    {
        using var queue = new ChatMessageSendQueue();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.EnqueueAsync(
            42,
            async _ =>
            {
                started.SetResult();
                await release.Task;
                return true;
            },
            CancellationToken.None);
        await started.Task;

        using var queuedCancellation = new CancellationTokenSource();
        var queued = Enumerable.Range(0, ChatMessageSendQueue.MaximumQueuedPerAccount)
            .Select(_ => queue.EnqueueAsync(
                42,
                _ => Task.FromResult(true),
                queuedCancellation.Token))
            .ToArray();
        var overflow = await queue.EnqueueAsync(
            42,
            _ => Task.FromResult(false),
            CancellationToken.None);

        Assert.False(overflow.Accepted);
        queuedCancellation.Cancel();
        release.SetResult();
        await active;
        await Task.WhenAll(queued.Select(async item =>
        {
            try
            {
                await item;
            }
            catch (OperationCanceledException)
            {
            }
        }));
    }
}
