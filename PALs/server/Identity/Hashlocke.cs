using System.Security.Cryptography;
using System.Text;
using Amazon;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;

namespace Palsys.Server.Identity;

public sealed class Hashlocke(
    UserManager<PalIdentityUser> users,
    PasswordResetStore resetStore,
    PasswordChangeEmailSender emailSender,
    IConfiguration configuration,
    TimeProvider timeProvider)
{
    private static readonly TimeSpan ResetLifetime = TimeSpan.FromMinutes(30);

    public async Task RequestChangeAsync(string email, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null
            || !await users.IsEmailConfirmedAsync(user)
            || !await users.HasPasswordAsync(user))
            return;

        var roles = await users.GetRolesAsync(user);
        if (roles.Any(role => role is "admin" or "developer")
            || !await resetStore.IsActiveLearnerAccountAsync(user.PalUserId, cancellationToken))
            return;

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var tokenHash = HashKey(token);
        var expiresAt = timeProvider.GetUtcNow().Add(ResetLifetime);
        await resetStore.ReplaceAsync(user.Id, tokenHash, expiresAt, cancellationToken);

        var baseUrl = GetPublicBaseUrl(configuration);
        var link = new Uri(baseUrl, $"/pals/change?shrededkey={Uri.EscapeDataString(token)}").AbsoluteUri;
        await emailSender.SendAsync(user.Email ?? email, link, cancellationToken);
    }

    public async Task<IdentityResult> ChangePasswordAsync(
        string token,
        string newPassword,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
            return InvalidResetKey();

        var tokenHash = HashKey(token);
        var userId = await resetStore.FindUserIdAsync(tokenHash, cancellationToken);
        if (userId is null)
            return InvalidResetKey();

        var user = await users.FindByIdAsync(userId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (user is null || !await resetStore.IsActiveLearnerAccountAsync(user.PalUserId, cancellationToken))
            return InvalidResetKey();

        foreach (var validator in users.PasswordValidators)
        {
            var validation = await validator.ValidateAsync(users, user, newPassword);
            if (!validation.Succeeded)
                return validation;
        }

        if (await resetStore.TryConsumeAsync(userId.Value, tokenHash, cancellationToken) is false)
            return InvalidResetKey();

        return await users.ResetPasswordAsync(user, token, newPassword);
    }

    private static byte[] HashKey(string token) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{token}\0shread"));

    private static Uri GetPublicBaseUrl(IConfiguration configuration)
    {
        var configured = configuration["PUBLIC_BASE_URL"];
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var baseUrl)
            || (baseUrl.Scheme != Uri.UriSchemeHttps
                && !(baseUrl.Scheme == Uri.UriSchemeHttp && baseUrl.IsLoopback)))
            throw new InvalidOperationException("PUBLIC_BASE_URL must be an HTTPS URL (HTTP is allowed for localhost development).");
        return new Uri(baseUrl.GetLeftPart(UriPartial.Authority));
    }

    private static IdentityResult InvalidResetKey() =>
        IdentityResult.Failed(new IdentityError
        {
            Code = "password_reset_key_invalid",
            Description = "This password change link is invalid, expired, or already used. Request a new link.",
        });
}

public sealed class PasswordResetStore(IConfiguration configuration)
{
    private readonly string connectionString = IdentityConnection.Build(configuration);

    public async Task<bool> IsActiveLearnerAccountAsync(long? palUserId, CancellationToken cancellationToken)
    {
        if (palUserId is null) return false;
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (
                SELECT 1
                FROM users AS pal_user
                INNER JOIN user_roles AS pal_user_role ON pal_user_role.user_id = pal_user.id
                INNER JOIN roles AS pal_role ON pal_role.id = pal_user_role.role_id
                WHERE pal_user.id = @user
                  AND pal_user.account_status = 'active'
                  AND pal_role.role_key IN ('student', 'tutor', 'tutee')
                  AND NOT EXISTS (
                      SELECT 1
                      FROM user_roles AS privileged_user_role
                      INNER JOIN roles AS privileged_role ON privileged_role.id = privileged_user_role.role_id
                      WHERE privileged_user_role.user_id = pal_user.id
                        AND privileged_role.role_key IN ('admin', 'developer')
                  )
            )
            """;
        command.Parameters.AddWithValue("@user", palUserId.Value);
        var isActiveLearner = await command.ExecuteScalarAsync(cancellationToken);
        return isActiveLearner is not null
            && Convert.ToBoolean(isActiveLearner, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task ReplaceAsync(
        long identityUserId,
        byte[] tokenHash,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO identity_password_reset_keys (identity_user_id, key_hash, expires_at)
            VALUES (@user, @hash, @expires)
            ON DUPLICATE KEY UPDATE
                key_hash = VALUES(key_hash),
                expires_at = VALUES(expires_at),
                issued_at = UTC_TIMESTAMP(3)
            """;
        command.Parameters.AddWithValue("@user", identityUserId);
        command.Parameters.AddWithValue("@hash", tokenHash);
        command.Parameters.AddWithValue("@expires", expiresAt.UtcDateTime);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long?> FindUserIdAsync(byte[] tokenHash, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT identity_user_id
            FROM identity_password_reset_keys
            WHERE key_hash = @hash AND expires_at > UTC_TIMESTAMP(3)
            LIMIT 1
            """;
        command.Parameters.AddWithValue("@hash", tokenHash);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull
            ? null
            : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<bool> TryConsumeAsync(
        long identityUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = """
            DELETE FROM identity_password_reset_keys
            WHERE identity_user_id = @user AND key_hash = @hash
              AND expires_at > UTC_TIMESTAMP(3)
            """;
        delete.Parameters.AddWithValue("@user", identityUserId);
        delete.Parameters.AddWithValue("@hash", tokenHash);
        if (await delete.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}

public sealed class PasswordChangeEmailSender(IConfiguration configuration)
{
    public async Task SendAsync(string recipient, string link, CancellationToken cancellationToken)
    {
        var sender = configuration["SENDER_EMAIL"]?.Trim();
        if (string.IsNullOrWhiteSpace(sender))
            throw new InvalidOperationException("SENDER_EMAIL must be configured for password change email delivery.");

        var regionName = configuration["AWS_REGION"];
        if (string.IsNullOrWhiteSpace(regionName))
            regionName = "ap-southeast-2";
        using var ses = new AmazonSimpleEmailServiceV2Client(new AmazonSimpleEmailServiceV2Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(regionName),
        });

        var templatePath = Path.Combine(AppContext.BaseDirectory, "Identity", "email", "chnpasswd.html");
        var template = await File.ReadAllTextAsync(templatePath, cancellationToken);
        const string placeholder = "{{ password_change_url }}";
        if (!template.Contains(placeholder, StringComparison.Ordinal))
            throw new InvalidOperationException("The password change email template is missing its link placeholder.");

        var safeLink = System.Text.Encodings.Web.HtmlEncoder.Default.Encode(link);
        var response = await ses.SendEmailAsync(new SendEmailRequest
        {
            FromEmailAddress = sender,
            Destination = new Destination { ToAddresses = [recipient] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = "Change your PALs password", Charset = "UTF-8" },
                    Body = new Body
                    {
                        Text = new Content
                        {
                            Data = $"Use this one-time link to change your PALs password: {link}\nIf you did not request this, ignore this email.",
                            Charset = "UTF-8",
                        },
                        Html = new Content
                        {
                            Data = template.Replace(placeholder, safeLink, StringComparison.Ordinal),
                            Charset = "UTF-8",
                        },
                    },
                },
            },
        }, cancellationToken);

        if (string.IsNullOrWhiteSpace(response.MessageId))
            throw new InvalidOperationException("SES did not confirm the password change email submission.");
    }
}
