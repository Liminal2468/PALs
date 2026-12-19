using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class ChatTypingRegistryTests
{
    [Fact]
    public void TypingIsVisibleOnlyToOtherUsersInTheSameConversation()
    {
        var clock = new TestTimeProvider();
        var registry = new ChatTypingRegistry(clock);
        registry.SetTyping(12, 34, true);

        Assert.True(registry.HasOtherUserTyping(12, 56));
        Assert.False(registry.HasOtherUserTyping(12, 34));
        Assert.False(registry.HasOtherUserTyping(99, 56));
    }

    [Fact]
    public void TypingExpiresAndCanBeCleared()
    {
        var clock = new TestTimeProvider();
        var registry = new ChatTypingRegistry(clock);
        registry.SetTyping(12, 34, true);
        registry.SetTyping(12, 56, true);

        registry.SetTyping(12, 34, false);
        Assert.True(registry.HasOtherUserTyping(12, 34));

        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.False(registry.HasOtherUserTyping(12, 34));
        Assert.False(registry.HasOtherUserTyping(12, 56));
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan duration) => now += duration;
    }
}
