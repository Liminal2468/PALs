using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class ChatMessageRulesTests
{
    [Fact]
    public void TryNormalizeTrimsMessageAndPreservesLineBreaks()
    {
        var accepted = ChatMessageRules.TryNormalize("  Hello\nthere  ", out var message);

        Assert.True(accepted);
        Assert.Equal("Hello\nthere", message);
    }

    [Fact]
    public void TryNormalizeRejectsBlankOversizedAndControlText()
    {
        Assert.False(ChatMessageRules.TryNormalize(" \t ", out _));
        Assert.False(ChatMessageRules.TryNormalize(new string('x', ChatMessageRules.MaximumLength + 1), out _));
        Assert.False(ChatMessageRules.TryNormalize("hello\u0000world", out _));
    }

    [Theory]
    [InlineData("That was damn rude.")]
    [InlineData("sh!t")]
    [InlineData("s h i t")]
    [InlineData("p.u.t.a.n.g. i.n.a")]
    [InlineData("send me porn")]
    public void ContainsBlockedContentRejectsProfanityExplicitTermsAndObfuscations(string message)
    {
        Assert.True(ChatMessageRules.ContainsBlockedContent(message));
    }

    [Theory]
    [InlineData("The class assignment is due tomorrow.")]
    [InlineData("We are studying human sexuality.")]
    [InlineData("Please share your notes.")]
    public void ContainsBlockedContentAllowsBenignTextAndSubstrings(string message)
    {
        Assert.False(ChatMessageRules.ContainsBlockedContent(message));
    }
}
