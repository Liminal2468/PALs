using Microsoft.Extensions.Configuration;
using Palsys.Server.Identity;

namespace Palsys.Server.Tests;

public sealed class PendingLoginFlowTests
{
    [Fact]
    public void VerificationCodeHasSixtySecondsFromIssuance()
    {
        var store = new PendingLoginStore(CreateConfig());
        var attempt = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");

        Assert.Equal(60, attempt.ExpiresInSeconds);
    }

    [Fact]
    public void VerificationCodeExpiresSixtySecondsAfterCreation()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-12-01T00:00:00Z"));
        var store = new PendingLoginStore(CreateConfig(), clock);
        var attempt = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");

        clock.Advance(TimeSpan.FromSeconds(60));

        Assert.Equal(PendingLoginVerificationStatus.Expired, store.Verify(attempt.AttemptId, attempt.Code).Status);
    }

    [Fact]
    public void VerificationCodeRemainsValidUntilItsSixtySecondExpiry()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-12-01T00:00:00Z"));
        var store = new PendingLoginStore(CreateConfig(), clock);
        var attempt = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");

        clock.Advance(TimeSpan.FromSeconds(59));

        Assert.Equal(PendingLoginVerificationStatus.Verified, store.Verify(attempt.AttemptId, attempt.Code).Status);
    }

    [Fact]
    public void UsedCodeCannotVerifyAnotherLoginDuringSixtySecondCooldown()
    {
        var clock = new MutableTimeProvider(DateTimeOffset.Parse("2026-12-01T00:00:00Z"));
        var store = new PendingLoginStore(CreateConfig(), clock, () => "123456");
        var first = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");
        Assert.Equal(PendingLoginVerificationStatus.Verified, store.Verify(first.AttemptId, first.Code).Status);

        clock.Advance(TimeSpan.FromSeconds(30));
        var second = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");
        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(PendingLoginVerificationStatus.RecentlyUsed, store.Verify(second.AttemptId, second.Code).Status);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(PendingLoginVerificationStatus.Verified, store.Verify(second.AttemptId, second.Code).Status);
    }

    [Fact]
    public void IncorrectCodeIsRejectedAndCorrectCodeVerifiesOnlyOnce()
    {
        var store = new PendingLoginStore(CreateConfig());
        var attempt = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");
        Assert.Equal(6, attempt.Code.Length);
        var incorrectCode = attempt.Code[0] == '0'
            ? "1" + attempt.Code[1..]
            : "0" + attempt.Code[1..];

        var rejected = store.Verify(attempt.AttemptId, incorrectCode);
        Assert.Equal(PendingLoginVerificationStatus.InvalidCode, rejected.Status);
        Assert.Null(rejected.Email);

        var accepted = store.Verify(attempt.AttemptId, attempt.Code);
        Assert.Equal(PendingLoginVerificationStatus.Verified, accepted.Status);
        Assert.Equal("student.123456@cubao.sti.edu.ph", accepted.Email);
        Assert.True(accepted.TermsAccepted);
        Assert.Equal(PendingLoginVerificationStatus.NotFound, store.Verify(attempt.AttemptId, attempt.Code).Status);
    }

    [Fact]
    public void RejectsEightDigitEmailVerificationConfiguration()
    {
        Assert.Throws<InvalidOperationException>(() => TotpConfig.Load(CreateConfiguration("8")));
    }

    [Fact]
    public void ResendCreatesANewAttemptForTheSameAcceptedLogin()
    {
        var store = new PendingLoginStore(CreateConfig());
        var first = store.Create("student.123456@cubao.sti.edu.ph", termsAccepted: true)
            ?? throw new InvalidOperationException("The pending login could not be created.");

        var resent = store.Resend(first.AttemptId)
            ?? throw new InvalidOperationException("The verification code could not be resent.");

        Assert.NotEqual(first.AttemptId, resent.AttemptId);
        var verified = store.Verify(resent.AttemptId, resent.Code);
        Assert.Equal(PendingLoginVerificationStatus.Verified, verified.Status);
        Assert.Equal("student.123456@cubao.sti.edu.ph", verified.Email);
        Assert.True(verified.TermsAccepted);
    }

    private static TotpConfig CreateConfig()
    {
        return TotpConfig.Load(CreateConfiguration());
    }

    private static IConfiguration CreateConfiguration(string? codeLength = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["SHARED_SECRET"] = "test-only-shared-secret",
            ["MAX_ATTEMPTS"] = "5",
        };
        if (codeLength is not null)
            settings["CODE_LENGTH"] = codeLength;
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialTime) : TimeProvider
    {
        private DateTimeOffset currentTime = initialTime;

        public override DateTimeOffset GetUtcNow() => currentTime;

        public void Advance(TimeSpan duration) => currentTime += duration;
    }
}
