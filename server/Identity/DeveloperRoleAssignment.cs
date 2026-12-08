using System.Net.Mail;
using MySqlConnector;

namespace Palsys.Server.Identity;

public static class DeveloperRoleAssignment
{
    public static async Task AssignAsync(
        string email,
        IConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = NormalizeEmail(email);
        await using var connection = new MySqlConnection(IdentityConnection.Build(configuration));
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var palsUserId = await FindPalsUserIdAsync(connection, transaction, normalizedEmail, cancellationToken);
        var identityUserId = await FindLinkedIdentityUserIdAsync(
            connection,
            transaction,
            normalizedEmail,
            palsUserId,
            cancellationToken);

        var identityRoleId = await EnsureIdentityRoleAsync(connection, transaction, cancellationToken);
        var palsRoleId = await EnsurePalsRoleAsync(connection, transaction, cancellationToken);
        await AssignIdentityRoleAsync(connection, transaction, identityUserId, identityRoleId, cancellationToken);
        await AssignPalsRoleAsync(connection, transaction, palsUserId, palsRoleId, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }

    private static string NormalizeEmail(string email)
    {
        var trimmedEmail = email.Trim();
        if (!MailAddress.TryCreate(trimmedEmail, out var parsedEmail)
            || !parsedEmail.Address.Equals(trimmedEmail, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A valid email address is required.", nameof(email));
        }

        return parsedEmail.Address.ToUpperInvariant();
    }

    private static async Task<long> FindPalsUserIdAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        string normalizedEmail,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT id
            FROM users
            WHERE LOWER(email) = LOWER(@email)
              AND account_status = 'active'
              AND is_dummy = 0
            LIMIT 2
            FOR UPDATE
            """;
        command.Parameters.AddWithValue("@email", normalizedEmail);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("No active, non-dummy PALs account exists for that email.");
        var userId = reader.GetInt64(0);
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Multiple PALs accounts match that email; no role was assigned.");
        return userId;
    }

    private static async Task<long> FindLinkedIdentityUserIdAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        string normalizedEmail,
        long palsUserId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Id, pal_user_id, EmailConfirmed, PasswordHash
            FROM identity_users
            WHERE NormalizedEmail = @email
            LIMIT 2
            FOR UPDATE
            """;
        command.Parameters.AddWithValue("@email", normalizedEmail);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("No Identity account exists for that email; no account was created.");
        var identityUserId = reader.GetInt64(0);
        long? linkedPalsUserId = reader.IsDBNull(1) ? null : reader.GetInt64(1);
        var emailConfirmed = reader.GetBoolean(2);
        var hasPassword = !reader.IsDBNull(3) && !string.IsNullOrEmpty(reader.GetString(3));
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Multiple Identity accounts match that email; no role was assigned.");
        if (linkedPalsUserId != palsUserId)
            throw new InvalidOperationException("The Identity account is not linked to the matching PALs account.");
        if (!emailConfirmed)
            throw new InvalidOperationException("The Identity account email is not confirmed.");
        if (!hasPassword)
            throw new InvalidOperationException("The Identity account does not have a password configured.");
        return identityUserId;
    }

    private static async Task<long> EnsureIdentityRoleAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var existingId = await FindRoleIdAsync(
            connection,
            transaction,
            "SELECT Id FROM identity_roles WHERE NormalizedName = 'DEVELOPER' LIMIT 2 FOR UPDATE",
            cancellationToken);
        if (existingId is not null) return existingId.Value;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO identity_roles (Name, NormalizedName, ConcurrencyStamp)
            VALUES ('developer', 'DEVELOPER', @stamp)
            """;
        command.Parameters.AddWithValue("@stamp", Guid.NewGuid().ToString("N"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        return command.LastInsertedId;
    }

    private static async Task<long> EnsurePalsRoleAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO roles (role_key, description)
                VALUES ('developer', 'PALs developer account')
                ON DUPLICATE KEY UPDATE role_key = VALUES(role_key)
                """;
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        var roleId = await FindRoleIdAsync(
            connection,
            transaction,
            "SELECT id FROM roles WHERE role_key = 'developer' LIMIT 2 FOR UPDATE",
            cancellationToken);
        return roleId ?? throw new InvalidOperationException("The PALs developer role could not be created.");
    }

    private static async Task<long?> FindRoleIdAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        string commandText,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var roleId = reader.GetInt64(0);
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("Multiple developer role records exist; no role was assigned.");
        return roleId;
    }

    private static async Task AssignIdentityRoleAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        long userId,
        long roleId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO identity_user_roles (UserId, RoleId)
            VALUES (@user_id, @role_id)
            ON DUPLICATE KEY UPDATE UserId = VALUES(UserId)
            """;
        command.Parameters.AddWithValue("@user_id", userId);
        command.Parameters.AddWithValue("@role_id", roleId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task AssignPalsRoleAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        long userId,
        long roleId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO user_roles (user_id, role_id)
            VALUES (@user_id, @role_id)
            ON DUPLICATE KEY UPDATE user_id = VALUES(user_id)
            """;
        command.Parameters.AddWithValue("@user_id", userId);
        command.Parameters.AddWithValue("@role_id", roleId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
