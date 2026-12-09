using MySqlConnector;

namespace Palsys.Server.Identity;

public sealed class ValidatorDeveloperAccessStore
{
    private readonly string connectionString;

    public ValidatorDeveloperAccessStore(IConfiguration configuration)
    {
        connectionString = IdentityConnection.Build(configuration);
    }

    public async Task<DateTimeOffset?> GetActiveAccessExpiresAtAsync(
        string email,
        long identityUserId,
        long palUserId,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (!ValidatorDeveloperAccessPolicy.IsAllowedEmail(normalizedEmail))
            return null;

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT grants.access_expires_at
            FROM validator_developer_access_grants grants
            JOIN identity_users identity_user
              ON identity_user.Id = grants.identity_user_id
            WHERE grants.identity_user_id = @identity_user_id
              AND grants.email = @email
              AND identity_user.Email = @email
              AND identity_user.pal_user_id = @pal_user_id
              AND identity_user.EmailConfirmed = TRUE
              AND grants.revoked_at IS NULL
              AND grants.access_expires_at > UTC_TIMESTAMP(3)
            LIMIT 1
            """;
        command.Parameters.AddWithValue("@identity_user_id", identityUserId);
        command.Parameters.AddWithValue("@email", normalizedEmail);
        command.Parameters.AddWithValue("@pal_user_id", palUserId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is DateTime expiresAt
            ? new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc))
            : null;
    }
}
