namespace Palsys.Server.Data;

public sealed class ChatTypingRegistry(TimeProvider timeProvider)
{
    private static readonly TimeSpan ActiveWindow = TimeSpan.FromSeconds(10);
    private readonly object gate = new();
    private readonly Dictionary<(long ConversationId, long UserId), DateTimeOffset> activeTypers = [];

    public void SetTyping(long conversationId, long userId, bool isTyping)
    {
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            RemoveExpired(now);
            var key = (conversationId, userId);
            if (isTyping)
                activeTypers[key] = now;
            else
                activeTypers.Remove(key);
        }
    }

    public bool HasOtherUserTyping(long conversationId, long userId)
    {
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            RemoveExpired(now);
            return activeTypers.Keys.Any(key =>
                key.ConversationId == conversationId && key.UserId != userId);
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var key in activeTypers
                     .Where(entry => now - entry.Value >= ActiveWindow)
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            activeTypers.Remove(key);
        }
    }
}
