using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Palsys.Server.Identity;

public enum PendingLoginVerificationStatus
{
    Verified,
    InvalidCode,
    Expired,
    AttemptsExceeded,
    RecentlyUsed,
    NotFound,
}

public sealed record PendingLoginStart(
    string AttemptId,
    string Email,
    string Code,
    int ExpiresInSeconds,
    int CodeLength);

public sealed record PendingLoginVerification(
    PendingLoginVerificationStatus Status,
    string? Email = null,
    bool TermsAccepted = false);

public sealed class PendingLoginStore
{
    private const int CodeLifetimeSeconds = 60;
    private const int ReplayCooldownSeconds = 30;
    private const int MaximumPendingAttempts = 10_000;
    private readonly TotpConfig config;
    private readonly TimeProvider timeProvider;
    private readonly Func<string> codeGenerator;
    private readonly ConcurrentDictionary<string, PendingAttempt> attempts = new(StringComparer.Ordinal);
    private readonly object replayedCodesLock = new();
    private readonly Dictionary<string, DateTimeOffset> replayedCodes = new(StringComparer.Ordinal);

    public PendingLoginStore(
        TotpConfig config,
        TimeProvider? timeProvider = null,
        Func<string>? codeGenerator = null)
    {
        this.config = config;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.codeGenerator = codeGenerator ?? GenerateCode;
    }

    public PendingLoginStart? Create(string email, bool termsAccepted)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var entry in attempts)
        {
            if (entry.Value.ExpiresAt <= now)
                attempts.TryRemove(entry.Key, out _);
        }
        if (attempts.Count >= MaximumPendingAttempts)
            return null;

        var attemptId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        var code = codeGenerator();
        if (code.Length != config.CodeLength || code.Any(character => !char.IsAsciiDigit(character)))
            throw new InvalidOperationException("The verification code generator returned an invalid code.");

        var expiresAt = now.AddSeconds(CodeLifetimeSeconds);
        var pending = new PendingAttempt(
            email,
            CreateAttemptCodeHash(attemptId, email, code),
            expiresAt,
            termsAccepted);
        attempts[attemptId] = pending;
        return new PendingLoginStart(attemptId, email, code, CodeLifetimeSeconds, config.CodeLength);
    }

    public PendingLoginStart? Resend(string attemptId)
    {
        if (!attempts.TryGetValue(attemptId, out var attempt))
            return null;

        lock (attempt)
        {
            if (attempt.Used || !attempts.ContainsKey(attemptId))
                return null;

            if (timeProvider.GetUtcNow() >= attempt.ExpiresAt)
            {
                attempts.TryRemove(attemptId, out _);
                return null;
            }

            return Create(attempt.Email, attempt.TermsAccepted);
        }
    }

    public PendingLoginVerification Verify(string attemptId, string code)
    {
        if (!attempts.TryGetValue(attemptId, out var attempt))
            return new PendingLoginVerification(PendingLoginVerificationStatus.NotFound);

        lock (attempt)
        {
            if (attempt.Used || !attempts.ContainsKey(attemptId))
                return new PendingLoginVerification(PendingLoginVerificationStatus.NotFound);

            var now = timeProvider.GetUtcNow();
            if (now >= attempt.ExpiresAt)
            {
                attempts.TryRemove(attemptId, out _);
                return new PendingLoginVerification(PendingLoginVerificationStatus.Expired);
            }

            if (attempt.Attempts >= config.MaxAttempts)
            {
                attempts.TryRemove(attemptId, out _);
                return new PendingLoginVerification(PendingLoginVerificationStatus.AttemptsExceeded);
            }

            var submittedHash = CreateAttemptCodeHash(attemptId, attempt.Email, code);
            if (!CryptographicOperations.FixedTimeEquals(attempt.CodeHash, submittedHash))
            {
                attempt.Attempts++;
                if (attempt.Attempts >= config.MaxAttempts)
                {
                    attempts.TryRemove(attemptId, out _);
                    return new PendingLoginVerification(PendingLoginVerificationStatus.AttemptsExceeded);
                }

                return new PendingLoginVerification(PendingLoginVerificationStatus.InvalidCode);
            }

            if (!TryMarkCodeAsUsed(attempt.Email, code, now))
                return new PendingLoginVerification(PendingLoginVerificationStatus.RecentlyUsed);

            attempt.Used = true;
            attempts.TryRemove(attemptId, out _);
            return new PendingLoginVerification(
                PendingLoginVerificationStatus.Verified,
                attempt.Email,
                attempt.TermsAccepted);
        }
    }

    private bool TryMarkCodeAsUsed(string email, string code, DateTimeOffset now)
    {
        var fingerprint = Convert.ToHexString(CreateReplayCodeHash(email, code));
        lock (replayedCodesLock)
        {
            var expiredKeys = replayedCodes
                .Where(entry => entry.Value <= now)
                .Select(entry => entry.Key)
                .ToArray();
            foreach (var key in expiredKeys)
            {
                replayedCodes.Remove(key);
            }

            if (replayedCodes.TryGetValue(fingerprint, out var expiresAt) && expiresAt > now)
                return false;

            replayedCodes[fingerprint] = now.AddSeconds(ReplayCooldownSeconds);
            return true;
        }
    }

    private byte[] CreateAttemptCodeHash(string attemptId, string email, string code)
    {
        var payload = Encoding.UTF8.GetBytes($"email-verification-attempt\n{attemptId}\n{email}\n{code}");
        return HMACSHA256.HashData(config.SharedSecret, payload);
    }

    private byte[] CreateReplayCodeHash(string email, string code)
    {
        var payload = Encoding.UTF8.GetBytes($"email-verification-replay\n{email}\n{code}");
        return HMACSHA256.HashData(config.SharedSecret, payload);
    }

    private static string GenerateCode()
    {
        return RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    public void Cancel(string attemptId)
    {
        if (attempts.TryGetValue(attemptId, out var attempt))
        {
            lock (attempt)
            {
                attempt.Used = true;
                attempts.TryRemove(attemptId, out _);
            }
        }
    }

    private sealed class PendingAttempt(
        string email,
        byte[] codeHash,
        DateTimeOffset expiresAt,
        bool termsAccepted)
    {
        public string Email { get; } = email;
        public byte[] CodeHash { get; } = codeHash;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool TermsAccepted { get; } = termsAccepted;
        public int Attempts { get; set; }
        public bool Used { get; set; }
    }
}
