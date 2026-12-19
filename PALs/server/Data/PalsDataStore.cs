using MySqlConnector;
using Palsys.Server.Identity;
using System.Security.Cryptography;
using System.Text.Json;

namespace Palsys.Server.Data;

// Shared account state carries dummy identity and expiry through lookups and sessions.
public sealed record PalsUser(
    long Id,
    string Email,
    string DisplayName,
    string Role,
    string Status,
    string? SchoolId = null,
    bool IsDummy = false,
    DateTime? DummyExpiresAt = null,
    bool TrustedAdminSession = false);
// Account summaries preserve dummy status for management and eligibility checks.
public sealed record PalsAccountSummary(
    long Id,
    string Email,
    string DisplayName,
    string Status,
    IReadOnlyList<string> Roles,
    bool IsDummy = false);
// Dummy-account administration data and creation outcomes.
public sealed record DummyAccountSummary(
    string DummyId,
    string Email,
    string DisplayName,
    string SchoolId,
    string Status,
    IReadOnlyList<string> Roles,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    bool IsExpired);
public enum DummyAccountCreateStatus { Created, AlreadyExists, Conflict, NoTutorSubject }
public sealed record DatabaseTableOverview(string Name, long? EstimatedRows, string? ActivityColumn, IReadOnlyList<long>? RecentActivity);
public sealed record DatabaseOverview(string ServerVersion, long TableCount, IReadOnlyList<DatabaseTableOverview> Tables);
public sealed record DatabaseTableColumn(string Name, string DataType, bool IsNullable);
public sealed record DatabaseTablePage(
    string Name,
    long TotalRows,
    int Page,
    int PageSize,
    string? ActivityColumn,
    IReadOnlyList<DatabaseTableColumn> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows);
public sealed record ChatConversation(
    long Id,
    string Subject,
    string SessionStatus,
    DateTime? ScheduledStartUtc,
    long? PeerUserId,
    string? PeerName,
    string? PeerRole,
    long? LastMessageId,
    string? LastMessage,
    DateTime? LastMessageSentAt);
public sealed record ChatStudentRecipient(long Id, string DisplayName);
public sealed record ChatMessage(
    long Id,
    string? ClientMessageId,
    long ConversationId,
    long SenderUserId,
    string SenderName,
    string Message,
    DateTime SentAt)
{
    public string SenderRole { get; init; } = "student";
    public IReadOnlyList<ChatMessageReaction> Reactions { get; init; } = [];
}
public sealed record ChatMessageReaction(string Reaction, int Count, bool ReactedByMe, IReadOnlyList<string> Reactors);
public enum ResourceRemovalStatus { Removed, NotFound, ConfirmationMismatch }
public sealed record ResourceRemovalResult(ResourceRemovalStatus Status, string? StorageKey);
public enum UserReportCreateStatus { Created, TargetNotFound, InvalidContext, RateLimited }
public sealed record UserReportCreateResult(UserReportCreateStatus Status, long? ReportId);
public sealed record PalsRecentLearningRequest(
    long Id,
    string Subject,
    string? Topic,
    string Status,
    string PreferredFormat,
    string? RequestedHelp,
    DateTimeOffset CreatedAt);
// Developer account-management profiles expose whether the account is a dummy.
public sealed record PalsUserManagementProfile(
    long Id,
    string Email,
    string DisplayName,
    string Status,
    IReadOnlyList<string> Roles,
    bool IsDummy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? DeletionRequestedAt,
    DateTimeOffset? AnonymizedAt,
    IReadOnlyList<PalsRecentLearningRequest> RecentRequests);
public enum UserDeletionMutationStatus
{
    Started,
    Completed,
    NotFound,
    InvalidState,
    ProtectedAccount,
    AlreadyScheduled,
    AlreadyFinalized,
    RecoveryExpired,
    InvalidChallenge,
    TooSoon,
}
public sealed record UserDeletionChallengeResult(
    UserDeletionMutationStatus Status,
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? ExpiresAt = null);

public enum ChatMessageWriteStatus
{
    Created,
    Duplicate,
    ClientMessageIdConflict,
    ConversationClosed,
    ConversationNotFound,
}

public sealed record ChatMessageWriteResult(ChatMessageWriteStatus Status, ChatMessage? Message);

public enum SessionStatusUpdateResult
{
    Updated,
    NotFound,
    InvalidTransition,
    InviteeResponseRequired,
    LearningRequestAlreadyMatched,
    LearningRequestUnavailable,
}

public enum LearningRequestDispositionResult
{
    Updated,
    NotFound,
    InvalidState,
}

public enum SessionRescheduleResult { Updated, NotFound, PolicyDenied }

public sealed class PalsDataStore
{
    private const int DatabaseActivityWindowDays = 14;
    private const int DatabaseTablePageSize = 25;
    private const int DatabaseMaximumPage = 1000;
    private const int DatabaseMaximumCellLength = 500;
    private const int ChatAuditRetentionDays = 90;
    private static readonly HashSet<string> RestrictedDatabaseTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin_credentials",
        "auth_attempts",
        "auth_identities",
        "developer_credentials",
        "web_sessions",
    };
    private static readonly string[] ActivityColumnPriority =
    [
        "sent_at",
        "occurred_at",
        "created_at",
        "updated_at",
        "joined_at",
        "on_date",
    ];

    private readonly string connectionString;

    public PalsDataStore(IConfiguration configuration)
    {
        var builder = new MySqlConnectionStringBuilder
        {
            Server = configuration["DB_HOST"] ?? "127.0.0.1",
            Port = uint.TryParse(configuration["DB_PORT"], out var port) ? port : 3306,
            UserID = configuration["DB_USER"] ?? "",
            Password = configuration["DB_PASSWORD"] ?? "",
            Database = configuration["DB_NAME"] ?? "",
            SslMode = MySqlSslMode.Preferred,
            ConnectionTimeout = 5,
        };
        connectionString = builder.ConnectionString;
    }

    public async Task<PalsUser?> FindUserAsync(string email, CancellationToken cancellationToken)
    {
        // Dummy accounts resolve only while unexpired and keep learner-role ordering.
        const string sql = """
            SELECT u.id, u.email, u.display_name, u.account_status, u.school_id,
                   u.is_dummy, u.dummy_expires_at,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id
                             ORDER BY CASE WHEN u.is_dummy THEN FIELD(r.role_key, 'student', 'tutor', 'tutee', 'admin', 'developer')
                                           ELSE FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') END
                             LIMIT 1), 'student')
                   AS role_key
            FROM users u
            WHERE u.email = @email AND u.account_status = 'active'
              AND (u.is_dummy = FALSE OR u.dummy_expires_at > UTC_TIMESTAMP(3))
            ORDER BY u.id ASC
            LIMIT 1
            """;
        var rows = await QueryAsync(sql, cancellationToken, ("@email", email.Trim().ToLowerInvariant()));
        if (rows.Count == 0) return null;
        var row = rows[0];
        return ToPalsUser(row);
    }

    public async Task<string?> FindAccountStatusByEmailAsync(string email, CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(
            "SELECT account_status FROM users WHERE email = @email LIMIT 1",
            cancellationToken,
            ("@email", email.Trim().ToLowerInvariant()));
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    public async Task<PalsUser?> FindUserByIdAsync(long userId, CancellationToken cancellationToken)
    {
        // ID-based lookup applies the same dummy expiry and learner-role rules.
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status, u.school_id,
                   u.is_dummy, u.dummy_expires_at,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id
                             ORDER BY CASE WHEN u.is_dummy THEN FIELD(r.role_key, 'student', 'tutor', 'tutee', 'admin', 'developer')
                                           ELSE FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') END
                             LIMIT 1), 'student')
                   AS role_key
            FROM users u
            WHERE u.id = @id AND u.account_status = 'active'
              AND (u.is_dummy = FALSE OR u.dummy_expires_at > UTC_TIMESTAMP(3))
            LIMIT 1
            """, cancellationToken, ("@id", userId));
        if (rows.Count == 0) return null;
        var row = rows[0];
        return ToPalsUser(row);
    }

    public async Task<Dictionary<string, object?>?> GetProfileAsync(long userId, CancellationToken cancellationToken)
    {
        // Profiles expose dummy markers and prioritize learner roles for dummy accounts.
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status, u.school_id,
                   u.is_dummy, u.dummy_expires_at,
                   sp.grade_level, COALESCE(sp.section, sp.strand) AS section, sp.bio,
                   sp.first_name, sp.last_name, sp.middle_initial, sp.profile_completed_at
            FROM users u
            LEFT JOIN student_profiles sp ON sp.user_id = u.id
            WHERE u.id = @id
            LIMIT 1
            """, cancellationToken, ("@id", userId));
        if (rows.Count == 0) return null;

        var row = rows[0];
        var roles = await QueryAsync("""
            SELECT r.role_key
            FROM user_roles ur JOIN roles r ON r.id = ur.role_id
            JOIN users u ON u.id = ur.user_id
            WHERE ur.user_id = @user
            ORDER BY CASE WHEN u.is_dummy THEN FIELD(r.role_key, 'student', 'tutor', 'tutee', 'admin', 'developer')
                          ELSE FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') END
            """, cancellationToken, ("@user", userId));
        var subjects = await QueryAsync("""
            SELECT s.name
            FROM user_subject_preferences usp JOIN subjects s ON s.id = usp.subject_id
            WHERE usp.user_id = @user AND s.is_active = TRUE
            ORDER BY s.name
            """, cancellationToken, ("@user", userId));

        var roleNames = roles.Select(item => Convert.ToString(item["role_key"]) ?? "").Where(value => value.Length > 0).ToArray();
        var subjectNames = subjects.Select(item => Convert.ToString(item["name"]) ?? "").Where(value => value.Length > 0).ToArray();
        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = Convert.ToInt64(row["id"]),
            ["email"] = Convert.ToString(row["email"]),
            ["display_name"] = Convert.ToString(row["display_name"]),
            ["school_id"] = Convert.ToString(row["school_id"]),
            ["is_dummy"] = Convert.ToBoolean(row["is_dummy"]),
            ["dummy"] = Convert.ToBoolean(row["is_dummy"]),
            ["dummy_expires_at"] = row["dummy_expires_at"] is DBNull ? null : row["dummy_expires_at"],
            ["account_status"] = Convert.ToString(row["account_status"]),
            ["grade"] = row["grade_level"] is null or DBNull
                ? null
                : Convert.ToInt32(row["grade_level"]) == 13
                    ? "College"
                    : $"Grade {Convert.ToInt32(row["grade_level"])}",
            ["section"] = Convert.ToString(row["section"]),
            ["bio"] = Convert.ToString(row["bio"]),
            ["first_name"] = row["first_name"] is DBNull ? null : Convert.ToString(row["first_name"]),
            ["last_name"] = row["last_name"] is DBNull ? null : Convert.ToString(row["last_name"]),
            ["middle_initial"] = row["middle_initial"] is DBNull ? null : Convert.ToString(row["middle_initial"]),
            ["profile_complete"] = row["profile_completed_at"] is not DBNull,
            ["role"] = roleNames.FirstOrDefault() ?? "student",
            ["roles"] = roleNames,
            ["subjects"] = subjectNames,
        };
    }

    public async Task<Dictionary<string, object?>?> GetPublicChatProfileAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        // Public profiles allow only active, unexpired dummy learner accounts.
        var rows = await QueryAsync("""
            SELECT u.id, u.display_name, sp.grade_level,
                   COALESCE(sp.section, sp.strand) AS section, sp.bio,
                   (SELECT r.role_key
                    FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                    WHERE ur.user_id = u.id
                    ORDER BY FIELD(r.role_key, 'tutor', 'tutee', 'student')
                    LIMIT 1) AS role_key
            FROM users u
            LEFT JOIN student_profiles sp ON sp.user_id = u.id
            WHERE u.id = @id
              AND u.account_status = 'active'
              AND (u.is_dummy = FALSE OR u.dummy_expires_at > UTC_TIMESTAMP(3))
              AND EXISTS (
                  SELECT 1 FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = u.id AND r.role_key IN ('student', 'tutor', 'tutee')
              )
              AND NOT EXISTS (
                  SELECT 1 FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = u.id AND r.role_key IN ('admin', 'developer')
              )
            LIMIT 1
            """, cancellationToken, ("@id", userId));
        if (rows.Count == 0) return null;

        var row = rows[0];
        var subjects = await QueryAsync("""
            SELECT s.name
            FROM user_subject_preferences usp
            JOIN subjects s ON s.id = usp.subject_id AND s.is_active = TRUE
            WHERE usp.user_id = @user
            ORDER BY s.name
            """, cancellationToken, ("@user", userId));
        int? gradeLevel = row["grade_level"] is null or DBNull
            ? null
            : Convert.ToInt32(row["grade_level"], System.Globalization.CultureInfo.InvariantCulture);

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            ["displayName"] = Convert.ToString(row["display_name"]),
            ["role"] = Convert.ToString(row["role_key"]) ?? "student",
            ["grade"] = gradeLevel is null ? null : gradeLevel == 13 ? "College" : $"Grade {gradeLevel}",
            ["section"] = row["section"] is DBNull ? null : Convert.ToString(row["section"]),
            ["bio"] = row["bio"] is DBNull ? null : Convert.ToString(row["bio"]),
            ["subjects"] = subjects.Select(subject => Convert.ToString(subject["name"]) ?? "").ToArray(),
        };
    }

    public async Task<PalsAccountSummary?> FindAccountSummaryAsync(long userId, CancellationToken cancellationToken)
    {
        // Account summaries preserve dummy status for management and eligibility checks.
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status, u.is_dummy,
                   GROUP_CONCAT(DISTINCT r.role_key ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') SEPARATOR ',') AS role_keys
            FROM users u
            LEFT JOIN user_roles ur ON ur.user_id = u.id
            LEFT JOIN roles r ON r.id = ur.role_id
            WHERE u.id = @id
            GROUP BY u.id, u.email, u.display_name, u.account_status
            LIMIT 1
            """, cancellationToken, ("@id", userId));
        if (rows.Count == 0) return null;
        var row = rows[0];
        var roles = (Convert.ToString(row["role_keys"]) ?? "student")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (roles.Length == 0) roles = ["student"];
        return new PalsAccountSummary(
            Convert.ToInt64(row["id"]),
            Convert.ToString(row["email"]) ?? "",
            Convert.ToString(row["display_name"]) ?? "",
            Convert.ToString(row["account_status"]) ?? "",
            roles,
            Convert.ToBoolean(row["is_dummy"], System.Globalization.CultureInfo.InvariantCulture));
    }

    public async Task<IReadOnlyList<PalsAccountSummary>> ListAccountSummariesAsync(CancellationToken cancellationToken)
    {
        // Bulk account summaries preserve dummy status for management and filtering.
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status, u.is_dummy,
                   GROUP_CONCAT(DISTINCT r.role_key ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') SEPARATOR ',') AS role_keys
            FROM users u
            LEFT JOIN user_roles ur ON ur.user_id = u.id
            LEFT JOIN roles r ON r.id = ur.role_id
            GROUP BY u.id, u.email, u.display_name, u.account_status
            ORDER BY u.email
            """, cancellationToken);
        return rows.Select(row =>
        {
            var roles = (Convert.ToString(row["role_keys"]) ?? "student")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (roles.Length == 0) roles = ["student"];
            return new PalsAccountSummary(
                Convert.ToInt64(row["id"]),
                Convert.ToString(row["email"]) ?? "",
                Convert.ToString(row["display_name"]) ?? "",
                Convert.ToString(row["account_status"]) ?? "",
                roles,
                Convert.ToBoolean(row["is_dummy"], System.Globalization.CultureInfo.InvariantCulture));
        }).ToArray();
    }

    public async Task<IReadOnlyList<SupportStaffAgent>> ListSupportAgentsAsync(CancellationToken cancellationToken)
    {
        // Dummy accounts are filtered from support-staff eligibility.
        var accounts = await ListAccountSummariesAsync(cancellationToken);
        return accounts
            .Where(SupportTicketRules.IsEligibleStaff)
            .Select(account => new SupportStaffAgent(
                account.Id,
                account.DisplayName,
                SupportTicketRules.StaffRole(account)!))
            .ToArray();
    }

    public async Task UpdateProfileAsync(
        long userId,
        string? displayName,
        string? firstName,
        string? lastName,
        string? middleInitial,
        int? grade,
        string? section,
        string? bio,
        IReadOnlyCollection<string>? subjects,
        bool completeOnboarding,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        if (displayName is not null)
            await ExecuteTransactionAsync(connection, transaction, "UPDATE users SET display_name = @name WHERE id = @id", cancellationToken, ("@name", displayName), ("@id", userId));

        var profileExists = Convert.ToInt32(await ScalarTransactionAsync(connection, transaction, "SELECT COUNT(*) FROM student_profiles WHERE user_id = @id", cancellationToken, ("@id", userId))) > 0;
        if (!profileExists)
        {
            if (grade is null
                || string.IsNullOrWhiteSpace(section)
                || string.IsNullOrWhiteSpace(firstName)
                || string.IsNullOrWhiteSpace(lastName))
                throw new ProfileRequirementsException("First name, last name, grade, and section are required to complete the profile.");
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO student_profiles
                    (user_id, first_name, last_name, middle_initial, grade_level, strand, bio, section, profile_completed_at)
                VALUES
                    (@user, @first_name, @last_name, @middle_initial, @grade, @section, @bio, @section,
                     IF(@complete, CURRENT_TIMESTAMP(3), NULL))
                """, cancellationToken,
                ("@user", userId), ("@first_name", firstName.Trim()), ("@last_name", lastName.Trim()),
                ("@middle_initial", middleInitial), ("@grade", grade), ("@section", section.Trim()),
                ("@bio", bio), ("@complete", completeOnboarding));
        }
        else
        {
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE student_profiles
                SET grade_level = COALESCE(@grade, grade_level),
                    strand = COALESCE(@section, strand),
                    section = COALESCE(@section, section),
                    bio = COALESCE(@bio, bio),
                    first_name = COALESCE(@first_name, first_name),
                    last_name = COALESCE(@last_name, last_name),
                    middle_initial = COALESCE(@middle_initial, middle_initial),
                    profile_completed_at = IF(@complete, COALESCE(profile_completed_at, CURRENT_TIMESTAMP(3)), profile_completed_at),
                    updated_at = CURRENT_TIMESTAMP(3)
                WHERE user_id = @user
                """, cancellationToken,
                ("@user", userId), ("@grade", grade),
                ("@section", string.IsNullOrWhiteSpace(section) ? null : section.Trim()),
                ("@bio", bio), ("@first_name", firstName?.Trim()),
                ("@last_name", lastName?.Trim()), ("@middle_initial", middleInitial),
                ("@complete", completeOnboarding));
        }

        if (completeOnboarding)
        {
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO roles (role_key, description)
                VALUES ('tutor', 'Student available to tutor peers'), ('tutee', 'Student seeking peer learning support')
                ON DUPLICATE KEY UPDATE description = VALUES(description)
                """, cancellationToken);
            foreach (var role in new[] { "tutor", "tutee" })
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO user_roles (user_id, role_id)
                    SELECT @user, id FROM roles WHERE role_key = @role
                    ON DUPLICATE KEY UPDATE user_id = VALUES(user_id)
                    """, cancellationToken, ("@user", userId), ("@role", role));
            }
        }

        if (subjects is not null)
        {
            await ExecuteTransactionAsync(connection, transaction, "DELETE FROM user_subject_preferences WHERE user_id = @user", cancellationToken, ("@user", userId));
            foreach (var subject in subjects.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO subjects (name, is_active) VALUES (@name, TRUE)
                    ON DUPLICATE KEY UPDATE is_active = TRUE
                    """, cancellationToken, ("@name", subject));
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO user_subject_preferences (user_id, subject_id)
                    SELECT @user, id FROM subjects WHERE name = @name
                    ON DUPLICATE KEY UPDATE user_id = VALUES(user_id)
                    """, cancellationToken, ("@user", userId), ("@name", subject));
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<long> CreateLearningRequestAsync(
        long userId,
        long subjectId,
        int? currentProficiency,
        string? requestedHelp,
        string preferredFormat,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO learning_requests (tutee_user_id, subject_id, current_proficiency, requested_help, preferred_format)
            VALUES (@user, @subject, @proficiency, @help, @format)
            """, cancellationToken,
            ("@user", userId),
            ("@subject", subjectId),
            ("@proficiency", currentProficiency),
            ("@help", requestedHelp),
            ("@format", preferredFormat));
        var requestId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return requestId;
    }

    public async Task<bool> DeleteLearningRequestAsync(
        long userId,
        long requestId,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var requests = await QueryTransactionAsync(connection, transaction, """
            SELECT request_status
            FROM learning_requests
            WHERE id = @request AND tutee_user_id = @user
            LIMIT 1 FOR UPDATE
            """, cancellationToken, ("@request", requestId), ("@user", userId));
        if (requests.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        if (!string.Equals(Convert.ToString(requests[0]["request_status"]), "open", StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ConnectionRequestConflictException("Only open learning requests can be deleted.");
        }

        var linkedSessions = Convert.ToInt32(await ScalarTransactionAsync(
            connection,
            transaction,
            """
            SELECT COUNT(*)
            FROM session_match_recommendations smr
            JOIN match_recommendations mr ON mr.id = smr.match_recommendation_id
            JOIN study_sessions ss ON ss.id = smr.study_session_id
            WHERE mr.learning_request_id = @request
            """,
            cancellationToken,
            ("@request", requestId)), System.Globalization.CultureInfo.InvariantCulture);
        if (linkedSessions > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ConnectionRequestConflictException("This request has session history and cannot be deleted.");
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@user, @user, 'learning_request_deleted', JSON_OBJECT('requestId', @request))
            """, cancellationToken, ("@user", userId), ("@request", requestId));
        await ExecuteTransactionAsync(connection, transaction, """
            DELETE FROM learning_requests
            WHERE id = @request AND tutee_user_id = @user AND request_status = 'open'
            """, cancellationToken, ("@request", requestId), ("@user", userId));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<LearningRequestDispositionResult> SetLearningRequestDispositionAsync(
        long userId,
        long requestId,
        string disposition,
        CancellationToken cancellationToken)
    {
        var (nextStatus, keepOpenAfterMatch) = disposition switch
        {
            "archive" => ("archived", false),
            "keep" => ("open", true),
            "delete" => ("deleted", false),
            _ => throw new ArgumentOutOfRangeException(nameof(disposition)),
        };

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var requestRows = await QueryTransactionAsync(connection, transaction, """
            SELECT request_status
            FROM learning_requests
            WHERE id = @request AND tutee_user_id = @user
            LIMIT 1 FOR UPDATE
            """, cancellationToken, ("@request", requestId), ("@user", userId));
        if (requestRows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return LearningRequestDispositionResult.NotFound;
        }

        if (Convert.ToString(requestRows[0]["request_status"]) != "matched")
        {
            await transaction.RollbackAsync(cancellationToken);
            return LearningRequestDispositionResult.InvalidState;
        }

        var acceptedSession = await ScalarTransactionAsync(connection, transaction, """
            SELECT COUNT(*)
            FROM match_recommendations mr
            JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
            JOIN study_sessions ss ON ss.id = smr.study_session_id
            WHERE mr.learning_request_id = @request
              AND ss.session_status = 'confirmed'
            """, cancellationToken, ("@request", requestId));
        if (Convert.ToInt32(acceptedSession, System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return LearningRequestDispositionResult.InvalidState;
        }

        await ExecuteTransactionAsync(connection, transaction, """
            UPDATE learning_requests
            SET request_status = @status,
                keep_open_after_match = @keep_open
            WHERE id = @request AND tutee_user_id = @user AND request_status = 'matched'
            """, cancellationToken,
            ("@status", nextStatus),
            ("@keep_open", keepOpenAfterMatch),
            ("@request", requestId),
            ("@user", userId));

        var tutors = await QueryTransactionAsync(connection, transaction, """
            SELECT DISTINCT sp.user_id
            FROM match_recommendations mr
            JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
            JOIN study_sessions ss ON ss.id = smr.study_session_id
            JOIN session_participants sp ON sp.study_session_id = ss.id
            WHERE mr.learning_request_id = @request
              AND sp.participant_role = 'tutor'
              AND sp.user_id <> @user
              AND ss.session_status IN ('requested', 'confirmed', 'completed', 'no_show')
            """, cancellationToken,
            ("@request", requestId), ("@user", userId));

        if (nextStatus is "archived" or "deleted")
        {
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE match_recommendations mr
                JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                JOIN study_sessions ss ON ss.id = smr.study_session_id
                SET mr.recommendation_status = 'withdrawn'
                WHERE mr.learning_request_id = @request
                  AND ss.session_status = 'requested'
                """, cancellationToken, ("@request", requestId));
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE study_sessions ss
                JOIN session_match_recommendations smr ON smr.study_session_id = ss.id
                JOIN match_recommendations mr ON mr.id = smr.match_recommendation_id
                SET ss.session_status = 'cancelled'
                WHERE mr.learning_request_id = @request
                  AND ss.session_status = 'requested'
                """, cancellationToken, ("@request", requestId));
        }

        var (eventType, title, summary) = disposition switch
        {
            "archive" => (
                "learning_request_archived",
                "Learning request archived",
                "The learner archived this request, so it is no longer available for new offers."),
            "keep" => (
                "learning_request_reopened",
                "Learning request kept open",
                "The learner kept this request open for additional tutor offers."),
            "delete" => (
                "learning_request_deleted",
                "Learning request removed",
                "The learner removed this request from the tutor directory."),
            _ => throw new ArgumentOutOfRangeException(nameof(disposition)),
        };
        foreach (var tutor in tutors)
        {
            await AddUserNotificationTransactionAsync(
                connection, transaction,
                Convert.ToInt64(tutor["user_id"], System.Globalization.CultureInfo.InvariantCulture),
                userId, eventType, "learning_request", requestId, title, summary, cancellationToken);
        }
        await AddAdminNotificationsTransactionAsync(
            connection, transaction, userId, eventType, "learning_request", requestId,
            title, summary, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return LearningRequestDispositionResult.Updated;
    }

    public async Task<(List<Dictionary<string, object?>> Items, long UnreadCount)> ListUserNotificationsAsync(
        long userId,
        int limit,
        CancellationToken cancellationToken,
        bool includeMessageEvents = true)
    {
        var items = await QueryAsync("""
            SELECT notification.id, notification.event_type, notification.entity_type,
                   notification.entity_id, notification.title, notification.summary,
                   notification.created_at, notification.read_at,
                   notification.actor_user_id, actor.display_name AS actor_name
            FROM user_notifications notification
            LEFT JOIN users actor ON actor.id = notification.actor_user_id
            WHERE notification.recipient_user_id = @user
              AND (@include_messages = TRUE OR notification.event_type <> 'message_received')
            ORDER BY notification.created_at DESC, notification.id DESC
            LIMIT @limit
            """, cancellationToken,
            ("@user", userId), ("@limit", limit), ("@include_messages", includeMessageEvents));
        foreach (var item in items)
        {
            item["created_at"] = UtcDateTime(item["created_at"]);
            item["read_at"] = item["read_at"] is null ? null : UtcDateTime(item["read_at"]);
        }

        var unreadCount = Convert.ToInt64(await ScalarAsync("""
            SELECT COUNT(*)
            FROM user_notifications
            WHERE recipient_user_id = @user AND read_at IS NULL
              AND (@include_messages = TRUE OR event_type <> 'message_received')
            """, cancellationToken, ("@user", userId), ("@include_messages", includeMessageEvents)),
            System.Globalization.CultureInfo.InvariantCulture);
        return (items, unreadCount);
    }

    public async Task<bool> MarkUserNotificationReadAsync(
        long userId,
        long notificationId,
        CancellationToken cancellationToken)
    {
        var updated = await ExecuteAsync("""
            UPDATE user_notifications
            SET read_at = COALESCE(read_at, UTC_TIMESTAMP(3))
            WHERE id = @notification AND recipient_user_id = @user
            """, cancellationToken,
            ("@notification", notificationId), ("@user", userId));
        if (updated > 0) return true;

        var exists = await ScalarAsync("""
            SELECT COUNT(*)
            FROM user_notifications
            WHERE id = @notification AND recipient_user_id = @user
            """, cancellationToken,
            ("@notification", notificationId), ("@user", userId));
        return Convert.ToInt32(exists, System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    public async Task<long> CreateConnectionSessionAsync(
        long learningRequestId,
        long tuteeUserId,
        long tutorUserId,
        long requesterUserId,
        long subjectId,
        string algorithmVersion,
        double matchScore,
        IReadOnlyDictionary<string, double?> scoreComponents,
        string explanation,
        DateTime scheduledStartUtc,
        DateTime scheduledEndUtc,
        CancellationToken cancellationToken)
    {
        if (requesterUserId != tuteeUserId && requesterUserId != tutorUserId)
            throw new ConnectionRequestConflictException("The requester is not part of this match.");

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var lockedRequests = await QueryTransactionAsync(connection, transaction, """
            SELECT lr.subject_id, subject.name AS subject_name
            FROM learning_requests lr
            JOIN subjects subject ON subject.id = lr.subject_id
            WHERE lr.id = @request AND lr.tutee_user_id = @tutee AND lr.request_status = 'open'
            FOR UPDATE
            """, cancellationToken,
            ("@request", learningRequestId), ("@tutee", tuteeUserId));
        if (lockedRequests.Count == 0
            || Convert.ToInt64(lockedRequests[0]["subject_id"], System.Globalization.CultureInfo.InvariantCulture) != subjectId)
            throw new ConnectionRequestConflictException("The learning request is no longer open for this match.");
        var subjectName = Convert.ToString(lockedRequests[0]["subject_name"])
            ?? throw new InvalidOperationException("The learning request subject has no name.");

        var eligiblePeerTutor = await ScalarTransactionAsync(connection, transaction, """
            SELECT COUNT(*)
            FROM users u
            WHERE u.id = @tutor AND u.account_status = 'active'
              AND EXISTS (
                  SELECT 1
                  FROM user_roles ur
                  JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = u.id
                    AND r.role_key IN ('student', 'tutor', 'tutee')
              )
            """, cancellationToken,
            ("@tutor", tutorUserId));
        if (Convert.ToInt32(eligiblePeerTutor, System.Globalization.CultureInfo.InvariantCulture) == 0)
            throw new ConnectionRequestConflictException("The peer offering support is no longer active.");

        var cooldownUntil = await ScalarTransactionAsync(connection, transaction, """
            SELECT mr.declined_until
            FROM learning_requests lr
            JOIN match_recommendations mr ON mr.learning_request_id = lr.id
            WHERE lr.tutee_user_id = @tutee
              AND mr.tutor_user_id = @tutor
              AND mr.declined_until > UTC_TIMESTAMP(3)
            ORDER BY mr.declined_until DESC
            LIMIT 1
            FOR UPDATE
            """, cancellationToken,
            ("@tutee", tuteeUserId), ("@tutor", tutorUserId));
        if (cooldownUntil is not null and not DBNull)
            throw new ConnectionRequestConflictException("This tutor cannot send another offer to this learner for two minutes after a decline.");

        var pendingSession = await ScalarTransactionAsync(connection, transaction, """
            SELECT ss.id
            FROM match_recommendations mr
            JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
            JOIN study_sessions ss ON ss.id = smr.study_session_id
            WHERE mr.learning_request_id = @request
              AND ss.session_status = 'requested'
            LIMIT 1
            """, cancellationToken,
            ("@request", learningRequestId));
        if (pendingSession is not null)
            throw new ConnectionRequestConflictException("An active session request already exists for this learning request.");

        var componentsJson = JsonSerializer.Serialize(scoreComponents);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO match_recommendations
                (learning_request_id, tutor_user_id, algorithm_version, match_score, score_components, explanation)
            VALUES (@request, @tutor, @algorithm, @score, @components, @explanation)
            ON DUPLICATE KEY UPDATE
                algorithm_version = VALUES(algorithm_version),
                match_score = VALUES(match_score),
                score_components = VALUES(score_components),
                explanation = VALUES(explanation),
                recommendation_status = IF(
                    recommendation_status IN ('declined', 'expired', 'withdrawn'),
                    'recommended',
                    recommendation_status),
                declined_until = NULL
            """, cancellationToken,
            ("@request", learningRequestId),
            ("@tutor", tutorUserId),
            ("@algorithm", algorithmVersion),
            ("@score", matchScore),
            ("@components", componentsJson),
            ("@explanation", explanation));
        var recommendationId = Convert.ToInt64(await ScalarTransactionAsync(connection, transaction, """
            SELECT id FROM match_recommendations
            WHERE learning_request_id = @request AND tutor_user_id = @tutor
            FOR UPDATE
            """, cancellationToken,
            ("@request", learningRequestId), ("@tutor", tutorUserId)));

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO study_sessions
                (session_type, subject_id, created_by_user_id, scheduled_start_utc, scheduled_end_utc, session_status)
            VALUES ('one_to_one', @subject, @requester, @start, @end, 'requested')
            """, cancellationToken,
            ("@subject", subjectId),
            ("@requester", requesterUserId),
            ("@start", scheduledStartUtc),
            ("@end", scheduledEndUtc));
        var sessionId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));

        var tuteeStatus = requesterUserId == tuteeUserId ? "accepted" : "invited";
        var tutorStatus = requesterUserId == tutorUserId ? "accepted" : "invited";
        DateTime? tuteeJoinedAt = tuteeStatus == "accepted" ? DateTime.UtcNow : null;
        DateTime? tutorJoinedAt = tutorStatus == "accepted" ? DateTime.UtcNow : null;
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO session_participants
                (study_session_id, user_id, participant_role, participation_status, joined_at)
            VALUES
                (@session, @tutee, 'tutee', @tutee_status, @tutee_joined),
                (@session, @tutor, 'tutor', @tutor_status, @tutor_joined)
            """, cancellationToken,
            ("@session", sessionId),
            ("@tutee", tuteeUserId),
            ("@tutee_status", tuteeStatus),
            ("@tutee_joined", tuteeJoinedAt),
            ("@tutor", tutorUserId),
            ("@tutor_status", tutorStatus),
            ("@tutor_joined", tutorJoinedAt));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO conversations (conversation_type, created_by_user_id, study_session_id)
            VALUES ('one_to_one', @creator, @session)
            """, cancellationToken,
            ("@creator", requesterUserId), ("@session", sessionId));
        var conversationId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO conversation_members (conversation_id, user_id, joined_at)
            SELECT @conversation, user_id, COALESCE(joined_at, UTC_TIMESTAMP(3))
            FROM session_participants
            WHERE study_session_id = @session
              AND participation_status IN ('invited', 'accepted')
            """, cancellationToken,
            ("@conversation", conversationId), ("@session", sessionId));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO session_match_recommendations (study_session_id, match_recommendation_id)
            VALUES (@session, @recommendation)
            """, cancellationToken,
            ("@session", sessionId), ("@recommendation", recommendationId));

        var claimedRequests = await ExecuteTransactionAsync(connection, transaction, """
            UPDATE learning_requests
            SET request_status = 'claimed'
            WHERE id = @request AND tutee_user_id = @tutee AND request_status = 'open'
            """, cancellationToken,
            ("@request", learningRequestId), ("@tutee", tuteeUserId));
        if (claimedRequests != 1)
            throw new ConnectionRequestConflictException("The learning request is no longer open for this match.");

        // pre-message scope
        if (requesterUserId == tutorUserId)
        {
            var message = TutorClaimMessageFormatter.Format(
                subjectName,
                scheduledStartUtc,
                DateTime.UtcNow);
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO messages
                    (conversation_id, sender_user_id, message_body, moderation_status, sent_at)
                VALUES (@conversation, @tutor, @message, 'visible', UTC_TIMESTAMP(3))
                """, cancellationToken,
                ("@conversation", conversationId),
                ("@tutor", tutorUserId),
                ("@message", message));
            var messageId = Convert.ToInt64(await ScalarTransactionAsync(
                connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));
            await AddUserNotificationTransactionAsync(
                connection, transaction, tuteeUserId, tutorUserId, "message_received",
                "message", messageId, "New message",
                $"A tutor sent a message in {subjectName}.", cancellationToken);
        }

        await AddUserNotificationTransactionAsync(
            connection, transaction, tuteeUserId, tutorUserId, "session_requested",
            "session", sessionId, "New session request",
            "A tutor sent a session request for your learning request.", cancellationToken);
        await AddAdminNotificationsTransactionAsync(
            connection, transaction, tutorUserId, "learning_request_claimed",
            "learning_request", learningRequestId, "Learning request claimed",
            "A tutor claimed a learner request by sending a session offer.", cancellationToken);
        await AddAdminNotificationsTransactionAsync(
            connection, transaction, tutorUserId, "session_requested",
            "session", sessionId, "New session request",
            "A tutor sent a session request to a learner.", cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return sessionId;
    }

    public async Task<IReadOnlyList<ChatConversation>> ListChatConversationsAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        // Dummy senders use learner-role ordering in conversation previews.
        var rows = await QueryAsync("""
            SELECT c.id, COALESCE(s.name, 'Direct message') AS subject,
                   COALESCE(ss.session_status, 'direct') AS session_status,
                   ss.scheduled_start_utc,
                   MAX(CASE WHEN peer_member.user_id <> @user THEN peer_member.user_id END) AS peer_user_id,
                   MAX(CASE WHEN peer_member.user_id <> @user THEN peer_user.display_name END) AS peer_name,
                   MAX(CASE WHEN peer_member.user_id <> @user THEN COALESCE(
                       peer.participant_role,
                       (SELECT peer_role.role_key
                        FROM user_roles peer_user_role
                        JOIN roles peer_role ON peer_role.id = peer_user_role.role_id
                        WHERE peer_user_role.user_id = peer_member.user_id
                        ORDER BY FIELD(peer_role.role_key, 'tutor', 'tutee', 'student', 'admin', 'developer')
                        LIMIT 1)
                   ) END) AS peer_role,
                   latest.id AS last_message_id, latest.message_body AS last_message,
                   latest.sent_at AS last_message_sent_at
            FROM conversations c
            LEFT JOIN study_sessions ss ON ss.id = c.study_session_id
            LEFT JOIN subjects s ON s.id = ss.subject_id
            JOIN conversation_members mine
              ON mine.conversation_id = c.id AND mine.user_id = @user AND mine.left_at IS NULL
            LEFT JOIN conversation_members peer_member
              ON peer_member.conversation_id = c.id AND peer_member.user_id <> @user AND peer_member.left_at IS NULL
            LEFT JOIN session_participants peer
              ON peer.study_session_id = ss.id AND peer.user_id = peer_member.user_id
            LEFT JOIN users peer_user ON peer_user.id = peer_member.user_id
            LEFT JOIN messages latest
              ON latest.id = (
                  SELECT m.id
                  FROM messages m
                  WHERE m.conversation_id = c.id AND m.moderation_status = 'visible'
                    AND NOT EXISTS (
                        SELECT 1 FROM chat_message_user_archives hidden
                        WHERE hidden.message_id = m.id AND hidden.user_id = @user
                    )
                  ORDER BY m.id DESC
                  LIMIT 1
              )
            WHERE c.archived_at IS NULL
            GROUP BY c.id, s.name, ss.session_status, ss.scheduled_start_utc,
                     ss.created_at, c.created_at, latest.id, latest.message_body, latest.sent_at
            ORDER BY COALESCE(latest.sent_at, ss.created_at, c.created_at) DESC, c.id DESC
            """, cancellationToken, ("@user", userId));

        return rows.Select(row => new ChatConversation(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["subject"]) ?? "",
            Convert.ToString(row["session_status"]) ?? "",
            row["scheduled_start_utc"] is null ? null : UtcDateTime(row["scheduled_start_utc"]),
            row["peer_user_id"] is null ? null : Convert.ToInt64(row["peer_user_id"], System.Globalization.CultureInfo.InvariantCulture),
            row["peer_name"] is null ? null : Convert.ToString(row["peer_name"]),
            row["peer_role"] is null ? null : Convert.ToString(row["peer_role"]),
            row["last_message_id"] is null ? null : Convert.ToInt64(row["last_message_id"], System.Globalization.CultureInfo.InvariantCulture),
            row["last_message"] is null ? null : Convert.ToString(row["last_message"]),
            row["last_message_sent_at"] is null ? null : UtcDateTime(row["last_message_sent_at"])))
            .ToArray();
    }

    public async Task<IReadOnlyList<ChatStudentRecipient>> SearchChatStudentsAsync(
        long tutorUserId,
        string query,
        CancellationToken cancellationToken)
    {
        // Dummy accounts are excluded from learner-to-learner chat search.
        var rows = await QueryAsync("""
            SELECT DISTINCT u.id, u.display_name
            FROM users u
            JOIN user_roles ur ON ur.user_id = u.id
            JOIN roles r ON r.id = ur.role_id AND r.role_key = 'student'
            WHERE u.id <> @tutor
              AND u.account_status = 'active'
              AND u.is_dummy = FALSE
              AND INSTR(LOWER(u.display_name), LOWER(@query)) > 0
              AND NOT EXISTS (
                  SELECT 1
                  FROM user_roles privileged_ur
                  JOIN roles privileged_role ON privileged_role.id = privileged_ur.role_id
                  WHERE privileged_ur.user_id = u.id
                    AND privileged_role.role_key IN ('admin', 'developer')
              )
            ORDER BY u.display_name
            LIMIT 25
            """, cancellationToken, ("@tutor", tutorUserId), ("@query", query));
        return rows.Select(row => new ChatStudentRecipient(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["display_name"]) ?? "Student")).ToArray();
    }

    public async Task<long?> GetOrCreateDirectChatConversationAsync(
        long tutorUserId,
        long studentUserId,
        CancellationToken cancellationToken)
    {
        // Dummy accounts cannot be selected as students in direct chats.
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var lockedUsers = await QueryTransactionAsync(connection, transaction, """
            SELECT id FROM users
            WHERE id IN (@tutor, @student)
            ORDER BY id
            FOR UPDATE
            """, cancellationToken, ("@tutor", tutorUserId), ("@student", studentUserId));
        if (lockedUsers.Count != 2)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        var eligible = Convert.ToInt32(await ScalarTransactionAsync(connection, transaction, """
            SELECT COUNT(*)
            FROM users tutor
            JOIN users student ON student.id = @student
            WHERE tutor.id = @tutor
              AND tutor.account_status = 'active'
              AND student.account_status = 'active'
              AND student.is_dummy = FALSE
              AND EXISTS (
                  SELECT 1 FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = tutor.id AND r.role_key = 'tutor'
              )
              AND EXISTS (
                  SELECT 1 FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = student.id AND r.role_key = 'student'
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = student.id AND r.role_key IN ('admin', 'developer')
              )
            """, cancellationToken, ("@tutor", tutorUserId), ("@student", studentUserId)));
        if (eligible == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        var existingId = await ScalarTransactionAsync(connection, transaction, """
            SELECT c.id
            FROM conversations c
            JOIN conversation_members tutor_member
              ON tutor_member.conversation_id = c.id
             AND tutor_member.user_id = @tutor
             AND tutor_member.left_at IS NULL
            JOIN conversation_members student_member
              ON student_member.conversation_id = c.id
             AND student_member.user_id = @student
             AND student_member.left_at IS NULL
            WHERE c.study_session_id IS NULL
              AND c.conversation_type = 'one_to_one'
              AND c.archived_at IS NULL
              AND (SELECT COUNT(*) FROM conversation_members members
                   WHERE members.conversation_id = c.id AND members.left_at IS NULL) = 2
            ORDER BY c.id DESC
            LIMIT 1
            FOR UPDATE
            """, cancellationToken, ("@tutor", tutorUserId), ("@student", studentUserId));
        if (existingId is not null && existingId is not DBNull)
        {
            var conversationId = Convert.ToInt64(existingId, System.Globalization.CultureInfo.InvariantCulture);
            await transaction.CommitAsync(cancellationToken);
            return conversationId;
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO conversations (conversation_type, created_by_user_id, study_session_id)
            VALUES ('one_to_one', @tutor, NULL)
            """, cancellationToken, ("@tutor", tutorUserId));
        var newConversationId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO conversation_members (conversation_id, user_id, joined_at)
            VALUES (@conversation, @tutor, UTC_TIMESTAMP(3)),
                   (@conversation, @student, UTC_TIMESTAMP(3))
            """, cancellationToken,
            ("@conversation", newConversationId),
            ("@tutor", tutorUserId),
            ("@student", studentUserId));
        await transaction.CommitAsync(cancellationToken);
        return newConversationId;
    }

    public async Task<bool> CanAccessChatConversationAsync(
        long conversationId,
        long userId,
        CancellationToken cancellationToken)
    {
        var count = await ScalarAsync("""
            SELECT COUNT(*)
            FROM conversations c
            JOIN conversation_members cm
              ON cm.conversation_id = c.id AND cm.user_id = @user AND cm.left_at IS NULL
            WHERE c.id = @conversation AND c.archived_at IS NULL
            """, cancellationToken, ("@conversation", conversationId), ("@user", userId));
        return Convert.ToInt32(count, System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    public async Task<IReadOnlyList<ChatMessage>> ListChatMessagesAsync(
        long conversationId,
        long viewerUserId,
        long? beforeMessageId,
        int limit,
        CancellationToken cancellationToken)
    {
        // Dummy senders use learner-role ordering in message history.
        var rows = await QueryAsync("""
            SELECT m.id, m.client_message_id, m.conversation_id, m.sender_user_id,
                   u.display_name AS sender_name,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id
                             ORDER BY CASE WHEN u.is_dummy THEN FIELD(r.role_key, 'student', 'tutor', 'tutee', 'admin', 'developer')
                                           ELSE FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') END
                             LIMIT 1), 'student')
                   AS sender_role,
                   m.message_body, m.sent_at
            FROM messages m
            JOIN users u ON u.id = m.sender_user_id
            WHERE m.conversation_id = @conversation
              AND m.moderation_status = 'visible'
              AND NOT EXISTS (
                  SELECT 1 FROM chat_message_user_archives hidden
                  WHERE hidden.message_id = m.id AND hidden.user_id = @viewer
              )
              AND (@before IS NULL OR m.id < @before)
            ORDER BY m.id DESC
            LIMIT @limit
            """, cancellationToken,
            ("@conversation", conversationId), ("@viewer", viewerUserId),
            ("@before", beforeMessageId), ("@limit", limit));
        var messages = rows.Select(ToChatMessage).Reverse().ToArray();
        if (messages.Length == 0) return messages;

        var parameters = messages.Select((message, index) =>
                (Name: $"@message_{index}", Value: (object?)message.Id))
            .ToArray();
        var placeholders = string.Join(", ", messages.Select((_, index) => $"@message_{index}"));
        var reactionRows = await QueryAsync($"""
            SELECT reactions.message_id, reactions.reaction, reactions.user_id,
                   users.display_name AS reactor_name
            FROM chat_message_reactions reactions
            JOIN users ON users.id = reactions.user_id
            WHERE reactions.message_id IN ({placeholders})
            ORDER BY reactions.message_id, reactions.reaction, users.display_name
            """, cancellationToken, parameters);
        var reactionsByMessage = reactionRows
            .GroupBy(row => Convert.ToInt64(row["message_id"], System.Globalization.CultureInfo.InvariantCulture))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ChatMessageReaction>)group
                    .GroupBy(row => Convert.ToString(row["reaction"]) ?? "")
                    .Select(reactions => new ChatMessageReaction(
                        reactions.Key,
                        reactions.Count(),
                        reactions.Any(row => Convert.ToInt64(row["user_id"], System.Globalization.CultureInfo.InvariantCulture) == viewerUserId),
                        reactions.Select(row => Convert.ToString(row["reactor_name"]) ?? "PALs user").ToArray()))
                    .ToArray());
        return messages.Select(message => message with
        {
            Reactions = reactionsByMessage.GetValueOrDefault(message.Id, []),
        }).ToArray();
    }

    public async Task<bool> HideChatMessageForUserAsync(
        long messageId,
        long userId,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var accessible = await QueryTransactionAsync(connection, transaction, """
            SELECT m.id
            FROM messages m
            JOIN conversations c ON c.id = m.conversation_id AND c.archived_at IS NULL
            JOIN conversation_members cm
              ON cm.conversation_id = c.id AND cm.user_id = @user AND cm.left_at IS NULL
            WHERE m.id = @message AND m.moderation_status = 'visible'
            FOR UPDATE
            """, cancellationToken, ("@message", messageId), ("@user", userId));
        if (accessible.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT IGNORE INTO chat_message_user_archives (message_id, user_id)
            VALUES (@message, @user)
            """, cancellationToken, ("@message", messageId), ("@user", userId));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public Task<List<Dictionary<string, object?>>> ListUserArchivedChatMessagesAsync(
        CancellationToken cancellationToken) =>
        QueryAsync("""
            SELECT archive.user_id AS archived_by_user_id,
                   archive_user.display_name AS archived_by_name,
                   m.id AS message_id, m.conversation_id, m.sender_user_id,
                   sender.display_name AS sender_name, m.message_body, m.sent_at,
                   archive.archived_at,
                   COALESCE(subject.name, 'Direct message') AS subject
            FROM chat_message_user_archives archive
            JOIN users archive_user ON archive_user.id = archive.user_id
            JOIN messages m ON m.id = archive.message_id
            JOIN users sender ON sender.id = m.sender_user_id
            JOIN conversations c ON c.id = m.conversation_id
            LEFT JOIN study_sessions session ON session.id = c.study_session_id
            LEFT JOIN subjects subject ON subject.id = session.subject_id
            ORDER BY archive.archived_at DESC, m.id DESC
            LIMIT 500
            """, cancellationToken);

    public async Task<bool> ToggleChatMessageReactionAsync(
        long messageId,
        long userId,
        string reaction,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var messageRows = await QueryTransactionAsync(connection, transaction, """
            SELECT m.id
            FROM messages m
            JOIN conversations c ON c.id = m.conversation_id AND c.archived_at IS NULL
            JOIN conversation_members cm
              ON cm.conversation_id = c.id AND cm.user_id = @user AND cm.left_at IS NULL
            WHERE m.id = @message AND m.moderation_status = 'visible'
            FOR UPDATE
            """, cancellationToken, ("@message", messageId), ("@user", userId));
        if (messageRows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var existingRows = await QueryTransactionAsync(connection, transaction, """
            SELECT reaction FROM chat_message_reactions
            WHERE message_id = @message AND user_id = @user
            FOR UPDATE
            """, cancellationToken, ("@message", messageId), ("@user", userId));
        if (existingRows.Count > 0
            && string.Equals(Convert.ToString(existingRows[0]["reaction"]), reaction, StringComparison.Ordinal))
        {
            await ExecuteTransactionAsync(connection, transaction, """
                DELETE FROM chat_message_reactions WHERE message_id = @message AND user_id = @user
                """, cancellationToken, ("@message", messageId), ("@user", userId));
        }
        else if (existingRows.Count > 0)
        {
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE chat_message_reactions SET reaction = @reaction, created_at = UTC_TIMESTAMP(3)
                WHERE message_id = @message AND user_id = @user
                """, cancellationToken,
                ("@reaction", reaction), ("@message", messageId), ("@user", userId));
        }
        else
        {
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO chat_message_reactions (message_id, user_id, reaction)
                VALUES (@message, @user, @reaction)
                """, cancellationToken,
                ("@message", messageId), ("@user", userId), ("@reaction", reaction));
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public Task<int> RecordChatModerationViolationAsync(
        long userId,
        long conversationId,
        string triggerCode,
        CancellationToken cancellationToken) =>
        ExecuteAsync("""
            INSERT INTO chat_moderation_violations
                (user_id, conversation_id, peer_user_id, trigger_code, created_at)
            SELECT @user, c.id, peer.user_id, @trigger, UTC_TIMESTAMP(3)
            FROM conversations c
            JOIN conversation_members mine
              ON mine.conversation_id = c.id AND mine.user_id = @user AND mine.left_at IS NULL
            JOIN conversation_members peer
              ON peer.conversation_id = c.id AND peer.user_id <> @user AND peer.left_at IS NULL
            WHERE c.id = @conversation AND c.archived_at IS NULL
            """, cancellationToken,
            ("@user", userId), ("@conversation", conversationId), ("@trigger", triggerCode));

    public Task<int> RecordChatApiCallAsync(
        long? accountUserId,
        long? conversationId,
        string method,
        string route,
        int responseStatus,
        bool rateLimited,
        int durationMs,
        CancellationToken cancellationToken) =>
        ExecuteAsync("""
            INSERT INTO chat_api_call_logs
                (account_user_id, conversation_id, http_method, route, response_status,
                 rate_limited, duration_ms, created_at)
            VALUES (@user, @conversation, @method, @route, @status, @limited, @duration, UTC_TIMESTAMP(3))
            """, cancellationToken,
            ("@user", accountUserId),
            ("@conversation", conversationId),
            ("@method", method),
            ("@route", route.Length > 160 ? route[..160] : route),
            ("@status", Math.Clamp(responseStatus, 100, 599)),
            ("@limited", rateLimited),
            ("@duration", Math.Max(durationMs, 0)));

    public Task<List<Dictionary<string, object?>>> ListChatMessageLogsAsync(CancellationToken cancellationToken) =>
        QueryAsync($"""
            SELECT m.id AS message_id, m.conversation_id, m.sender_user_id,
                   u.display_name AS sender_name,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS sender_role,
                   m.moderation_status, m.sent_at
            FROM messages m
            JOIN users u ON u.id = m.sender_user_id
            WHERE m.sent_at >= UTC_TIMESTAMP(3) - INTERVAL {ChatAuditRetentionDays} DAY
            ORDER BY m.id DESC
            LIMIT 1000
            """, cancellationToken);

    public Task<List<Dictionary<string, object?>>> ListChatApiCallLogsAsync(CancellationToken cancellationToken) =>
        QueryAsync($"""
            SELECT log.id, log.account_user_id, u.display_name AS account_name,
                   log.conversation_id, log.http_method, log.route, log.response_status,
                   log.rate_limited, log.duration_ms, log.created_at
            FROM chat_api_call_logs log
            LEFT JOIN users u ON u.id = log.account_user_id
            WHERE log.created_at >= UTC_TIMESTAMP(3) - INTERVAL {ChatAuditRetentionDays} DAY
            ORDER BY log.id DESC
            LIMIT 500
            """, cancellationToken);

    public Task<List<Dictionary<string, object?>>> ListChatModerationViolationsAsync(CancellationToken cancellationToken) =>
        QueryAsync($"""
            SELECT violation.id, violation.user_id, offender.display_name AS user_name,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = offender.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS user_role,
                   violation.conversation_id, violation.peer_user_id,
                   peer.display_name AS peer_name, violation.trigger_code, violation.created_at
            FROM chat_moderation_violations violation
            JOIN users offender ON offender.id = violation.user_id
            JOIN users peer ON peer.id = violation.peer_user_id
            WHERE violation.created_at >= UTC_TIMESTAMP(3) - INTERVAL {ChatAuditRetentionDays} DAY
            ORDER BY violation.id DESC
            LIMIT 500
            """, cancellationToken);

    public Task<List<Dictionary<string, object?>>> ListLearningRequestsForDeveloperAsync(CancellationToken cancellationToken) =>
        QueryAsync("""
            SELECT lr.id, lr.tutee_user_id AS requester_user_id,
                   u.display_name AS requester_name, u.email AS requester_email,
                   lr.subject_id, s.name AS subject, lr.topic_id, topic.name AS topic,
                   lr.current_proficiency,
                   lr.requested_help, lr.preferred_format, lr.request_status,
                   lr.created_at, lr.updated_at
            FROM learning_requests lr
            JOIN users u ON u.id = lr.tutee_user_id
            JOIN subjects s ON s.id = lr.subject_id
            LEFT JOIN topics topic ON topic.id = lr.topic_id
            ORDER BY lr.created_at DESC, lr.id DESC
            LIMIT 500
            """, cancellationToken);

    public Task<List<Dictionary<string, object?>>> ListSystemAnnouncementsAsync(
        string? recipientRole,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        QueryAsync("""
            SELECT announcement.id, announcement.author_user_id,
                   author.display_name AS author_name, announcement.title,
                   announcement.message_body, announcement.audience_role,
                   announcement.status, announcement.published_at, announcement.updated_at
            FROM system_announcements announcement
            JOIN users author ON author.id = announcement.author_user_id
            WHERE (@include_archived = TRUE OR announcement.status = 'published')
              AND (@recipient_role IS NULL
                   OR announcement.audience_role = 'all_learners'
                   OR announcement.audience_role = @recipient_role)
            ORDER BY announcement.published_at DESC, announcement.id DESC
            LIMIT 200
            """, cancellationToken,
            ("@recipient_role", recipientRole),
            ("@include_archived", includeArchived));

    public Task<List<Dictionary<string, object?>>> ListMaintenanceNoticesAsync(
        bool activeOnly,
        int limit,
        CancellationToken cancellationToken) =>
        QueryAsync("""
            SELECT notice.id, notice.author_user_id, author.display_name AS author_name,
                   notice.message_body,
                   DATE_FORMAT(notice.maintenance_at_utc, '%Y-%m-%dT%H:%i:%s.%fZ') AS maintenance_at_utc,
                   DATE_FORMAT(notice.expires_at_utc, '%Y-%m-%dT%H:%i:%s.%fZ') AS expires_at_utc,
                   DATE_FORMAT(notice.published_at_utc, '%Y-%m-%dT%H:%i:%s.%fZ') AS published_at_utc,
                   CASE
                       WHEN notice.expires_at_utc <= UTC_TIMESTAMP(3) THEN 'post_maintenance'
                       WHEN notice.maintenance_at_utc <= UTC_TIMESTAMP(3) THEN 'maintenance'
                       ELSE 'pre_maintenance'
                   END AS notice_status
            FROM maintenance_notices notice
            JOIN users author ON author.id = notice.author_user_id
            WHERE (@active_only = FALSE OR (
                notice.published_at_utc <= UTC_TIMESTAMP(3)
                AND notice.expires_at_utc > UTC_TIMESTAMP(3) - INTERVAL 30 MINUTE
            ))
            ORDER BY notice.published_at_utc DESC, notice.id DESC
            LIMIT @limit
            """, cancellationToken,
            ("@active_only", activeOnly),
            ("@limit", limit));

    public async Task<Dictionary<string, object?>?> FindMaintenanceNoticeAsync(
        long id,
        CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT notice.id, notice.author_user_id, author.display_name AS author_name,
                   notice.message_body,
                   DATE_FORMAT(notice.maintenance_at_utc, '%Y-%m-%dT%H:%i:%s.%fZ') AS maintenance_at_utc,
                   DATE_FORMAT(notice.expires_at_utc, '%Y-%m-%dT%H:%i:%s.%fZ') AS expires_at_utc,
                   DATE_FORMAT(notice.published_at_utc, '%Y-%m-%dT%H:%i:%s.%fZ') AS published_at_utc,
                   CASE
                       WHEN notice.expires_at_utc <= UTC_TIMESTAMP(3) THEN 'post_maintenance'
                       WHEN notice.maintenance_at_utc <= UTC_TIMESTAMP(3) THEN 'maintenance'
                       ELSE 'pre_maintenance'
                   END AS notice_status
            FROM maintenance_notices notice
            JOIN users author ON author.id = notice.author_user_id
            WHERE notice.id = @id
            LIMIT 1
            """, cancellationToken, ("@id", id));
        return rows.FirstOrDefault();
    }

    public async Task<long> CreateSupportTicketAsync(
        long requesterUserId,
        string category,
        string subject,
        string message,
        SupportStaffAgent assignedStaff,
        CancellationToken cancellationToken)
    {
        // Dummy accounts cannot be assigned as support staff.
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var inserted = await ExecuteTransactionAsync(
            connection,
            transaction,
            """
            INSERT INTO support_tickets
                (requester_user_id, assigned_user_id, category, subject, message)
            SELECT @requester_user_id, staff.id, @category, @subject, @message
            FROM users staff
            WHERE staff.id = @assigned_user_id
              AND staff.account_status = 'active'
              AND staff.is_dummy = FALSE
              AND EXISTS (
                  SELECT 1
                  FROM user_roles ur
                  JOIN roles r ON r.id = ur.role_id
                  WHERE ur.user_id = staff.id
                    AND r.role_key IN ('admin', 'developer', 'tutor')
              )
            """,
            cancellationToken,
            ("@requester_user_id", requesterUserId),
            ("@assigned_user_id", assignedStaff.Id),
            ("@category", category),
            ("@subject", subject),
            ("@message", message));
        if (inserted != 1)
            throw new InvalidOperationException("The selected support staff account is no longer available.");

        var id = Convert.ToInt64(
            await ScalarTransactionAsync(
                connection,
                transaction,
                "SELECT LAST_INSERT_ID()",
                cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
        await transaction.CommitAsync(cancellationToken);
        return id;
    }

    public async Task<IReadOnlyList<SupportTicketSummary>> ListSupportTicketsAsync(
        long? requesterUserId,
        CancellationToken cancellationToken,
        long? ticketId = null)
    {
        var rows = await QueryAsync("""
            SELECT ticket.id, ticket.category, ticket.subject, ticket.ticket_status,
                   ticket.requester_user_id, requester.display_name AS requester_name,
                   ticket.assigned_user_id AS assigned_staff_user_id,
                   assigned.display_name AS assigned_staff_name,
                   (SELECT r.role_key
                    FROM user_roles ur
                    JOIN roles r ON r.id = ur.role_id
                    WHERE ur.user_id = assigned.id
                      AND r.role_key IN ('admin', 'developer', 'tutor')
                    ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor')
                    LIMIT 1) AS assigned_staff_role,
                   COALESCE(
                       (SELECT reply.message_body
                        FROM support_ticket_messages reply
                        WHERE reply.ticket_id = ticket.id
                        ORDER BY reply.created_at DESC, reply.id DESC
                        LIMIT 1),
                       ticket.message) AS last_message,
                   ticket.created_at, ticket.updated_at
            FROM support_tickets ticket
            JOIN users requester ON requester.id = ticket.requester_user_id
            LEFT JOIN users assigned ON assigned.id = ticket.assigned_user_id
            WHERE (@requester_user_id IS NULL OR ticket.requester_user_id = @requester_user_id)
              AND (@ticket_id IS NULL OR ticket.id = @ticket_id)
            ORDER BY ticket.updated_at DESC, ticket.id DESC
            LIMIT 500
            """, cancellationToken,
            ("@requester_user_id", requesterUserId),
            ("@ticket_id", ticketId));
        return rows.Select(ToSupportTicketSummary).ToArray();
    }

    public async Task<SupportTicketThread?> GetSupportTicketThreadAsync(
        long ticketId,
        long? requesterUserId,
        CancellationToken cancellationToken)
    {
        var ticket = (await ListSupportTicketsAsync(requesterUserId, cancellationToken, ticketId))
            .FirstOrDefault(item => item.Id == ticketId);
        if (ticket is null) return null;

        var openingRows = await QueryAsync("""
            SELECT ticket.message, ticket.created_at, ticket.requester_user_id,
                   requester.display_name AS requester_name,
                   COALESCE(
                       (SELECT r.role_key
                        FROM user_roles ur
                        JOIN roles r ON r.id = ur.role_id
                        WHERE ur.user_id = requester.id
                        ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student')
                        LIMIT 1),
                       'student') AS requester_role
            FROM support_tickets ticket
            JOIN users requester ON requester.id = ticket.requester_user_id
            WHERE ticket.id = @ticket_id
              AND (@requester_user_id IS NULL OR ticket.requester_user_id = @requester_user_id)
            LIMIT 1
            """, cancellationToken,
            ("@ticket_id", ticketId),
            ("@requester_user_id", requesterUserId));
        if (openingRows.Count == 0) return null;

        var opening = openingRows[0];
        var messages = new List<SupportTicketMessage>
        {
            new(
                0,
                Convert.ToInt64(opening["requester_user_id"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(opening["requester_name"]) ?? "",
                Convert.ToString(opening["requester_role"]) ?? "student",
                Convert.ToString(opening["message"]) ?? "",
                new DateTimeOffset(UtcDateTime(opening["created_at"])),
                false),
        };
        var replies = await QueryAsync("""
            SELECT reply.id, reply.sender_user_id, sender.display_name AS sender_name,
                   COALESCE(
                       (SELECT r.role_key
                        FROM user_roles ur
                        JOIN roles r ON r.id = ur.role_id
                        WHERE ur.user_id = sender.id
                        ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student')
                        LIMIT 1),
                       'student') AS sender_role,
                   reply.message_body, reply.created_at,
                   EXISTS (
                       SELECT 1
                       FROM user_roles ur
                       JOIN roles r ON r.id = ur.role_id
                       WHERE ur.user_id = sender.id
                         AND sender.id <> ticket.requester_user_id
                         AND r.role_key IN ('admin', 'developer', 'tutor')
                   ) AS is_support_staff
            FROM support_ticket_messages reply
            JOIN users sender ON sender.id = reply.sender_user_id
            JOIN support_tickets ticket ON ticket.id = reply.ticket_id
            WHERE reply.ticket_id = @ticket_id
            ORDER BY reply.created_at, reply.id
            LIMIT 500
            """, cancellationToken, ("@ticket_id", ticketId));
        messages.AddRange(replies.Select(row => new SupportTicketMessage(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt64(row["sender_user_id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["sender_name"]) ?? "",
            Convert.ToString(row["sender_role"]) ?? "student",
            Convert.ToString(row["message_body"]) ?? "",
            new DateTimeOffset(UtcDateTime(row["created_at"])),
            Convert.ToBoolean(row["is_support_staff"], System.Globalization.CultureInfo.InvariantCulture))));
        return new SupportTicketThread(ticket, messages);
    }

    public async Task<bool> AddSupportTicketMessageAsync(
        long ticketId,
        long senderUserId,
        string message,
        bool isSupportStaff,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var tickets = await QueryTransactionAsync(
            connection,
            transaction,
            """
            SELECT requester_user_id, ticket_status
            FROM support_tickets
            WHERE id = @ticket_id
            LIMIT 1
            FOR UPDATE
            """,
            cancellationToken,
            ("@ticket_id", ticketId));
        if (tickets.Count == 0
            || (!isSupportStaff && Convert.ToInt64(tickets[0]["requester_user_id"], System.Globalization.CultureInfo.InvariantCulture) != senderUserId)
            || Convert.ToString(tickets[0]["ticket_status"]) is "resolved" or "closed")
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await ExecuteTransactionAsync(
            connection,
            transaction,
            """
            INSERT INTO support_ticket_messages (ticket_id, sender_user_id, message_body)
            VALUES (@ticket_id, @sender_user_id, @message)
            """,
            cancellationToken,
            ("@ticket_id", ticketId),
            ("@sender_user_id", senderUserId),
            ("@message", message));
        await ExecuteTransactionAsync(
            connection,
            transaction,
            """
            UPDATE support_tickets
            SET ticket_status = IF(@is_support_staff AND ticket_status = 'open', 'in_review', ticket_status),
                updated_at = UTC_TIMESTAMP(3)
            WHERE id = @ticket_id
            """,
            cancellationToken,
            ("@is_support_staff", isSupportStaff),
            ("@ticket_id", ticketId));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<long> CreateSystemAnnouncementAsync(
        long authorUserId,
        string title,
        string message,
        string audienceRole,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO system_announcements (author_user_id, title, message_body, audience_role)
            VALUES (@author, @title, @message, @audience);
            SELECT LAST_INSERT_ID();
            """;
        command.CommandTimeout = 10;
        command.Parameters.AddWithValue("@author", authorUserId);
        command.Parameters.AddWithValue("@title", title);
        command.Parameters.AddWithValue("@message", message);
        command.Parameters.AddWithValue("@audience", audienceRole);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<long> CreateMaintenanceNoticeAsync(
        long authorUserId,
        string message,
        DateTime maintenanceAtUtc,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO maintenance_notices (
                author_user_id, message_body, maintenance_at_utc, expires_at_utc, published_at_utc
            )
            VALUES (@author, @message, @maintenance_at, @expires_at, UTC_TIMESTAMP(3));
            SELECT LAST_INSERT_ID();
            """;
        command.CommandTimeout = 10;
        command.Parameters.AddWithValue("@author", authorUserId);
        command.Parameters.AddWithValue("@message", message);
        command.Parameters.AddWithValue("@maintenance_at", maintenanceAtUtc);
        command.Parameters.AddWithValue("@expires_at", expiresAtUtc);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static SupportTicketSummary ToSupportTicketSummary(Dictionary<string, object?> row) =>
        new(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["category"]) ?? "Other",
            Convert.ToString(row["subject"]) ?? "PALs support ticket",
            Convert.ToString(row["ticket_status"]) ?? "open",
            Convert.ToInt64(row["requester_user_id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["requester_name"]) ?? "",
            row["assigned_staff_user_id"] is null
                ? null
                : Convert.ToInt64(row["assigned_staff_user_id"], System.Globalization.CultureInfo.InvariantCulture),
            OptionalString(row, "assigned_staff_name"),
            OptionalString(row, "assigned_staff_role"),
            Convert.ToString(row["last_message"]) ?? "",
            new DateTimeOffset(UtcDateTime(row["created_at"])),
            new DateTimeOffset(UtcDateTime(row["updated_at"])));

    private static string? OptionalString(IReadOnlyDictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) ? Convert.ToString(value) : null;

    public async Task<int> PruneChatAuditDataAsync(CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var callCount = await ExecuteTransactionAsync(connection, transaction, $"""
            DELETE FROM chat_api_call_logs
            WHERE created_at < UTC_TIMESTAMP(3) - INTERVAL {ChatAuditRetentionDays} DAY
            """, cancellationToken);
        var violationCount = await ExecuteTransactionAsync(connection, transaction, $"""
            DELETE FROM chat_moderation_violations
            WHERE created_at < UTC_TIMESTAMP(3) - INTERVAL {ChatAuditRetentionDays} DAY
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return callCount + violationCount;
    }

    public async Task<ChatMessageWriteResult> SaveChatMessageAsync(
        long conversationId,
        long senderUserId,
        Guid clientMessageId,
        string message,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var accessRows = await QueryTransactionAsync(connection, transaction, """
            SELECT c.study_session_id, ss.session_status,
                   COALESCE(subject.name, 'Direct message') AS subject
            FROM conversations c
            LEFT JOIN study_sessions ss ON ss.id = c.study_session_id
            LEFT JOIN subjects subject ON subject.id = ss.subject_id
            JOIN conversation_members cm
              ON cm.conversation_id = c.id AND cm.user_id = @user AND cm.left_at IS NULL
            WHERE c.id = @conversation AND c.archived_at IS NULL
            FOR UPDATE
            """, cancellationToken, ("@conversation", conversationId), ("@user", senderUserId));
        if (accessRows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ChatMessageWriteStatus.ConversationNotFound, null);
        }

        var isSessionConversation = accessRows[0]["study_session_id"] is not null;
        var sessionStatus = Convert.ToString(accessRows[0]["session_status"]) ?? "";
        if (isSessionConversation && sessionStatus is ("cancelled" or "no_show"))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ChatMessageWriteStatus.ConversationClosed, null);
        }

        var existingRows = await QueryTransactionAsync(connection, transaction, """
            SELECT m.id, m.client_message_id, m.conversation_id, m.sender_user_id,
                   u.display_name AS sender_name,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS sender_role,
                   m.message_body, m.sent_at
            FROM messages m
            JOIN users u ON u.id = m.sender_user_id
            WHERE m.conversation_id = @conversation
              AND m.sender_user_id = @user
              AND m.client_message_id = @client_id
            LIMIT 1
            """, cancellationToken,
            ("@conversation", conversationId),
            ("@user", senderUserId),
            ("@client_id", clientMessageId.ToString("D")));
        if (existingRows.Count > 0)
        {
            var existing = ToChatMessage(existingRows[0]);
            await transaction.CommitAsync(cancellationToken);
            return string.Equals(existing.Message, message, StringComparison.Ordinal)
                ? new(ChatMessageWriteStatus.Duplicate, existing)
                : new(ChatMessageWriteStatus.ClientMessageIdConflict, null);
        }

        var sentAt = DateTime.UtcNow;
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO messages
                (conversation_id, sender_user_id, client_message_id, message_body, moderation_status, sent_at)
            VALUES (@conversation, @user, @client_id, @message, 'visible', @sent_at)
            """, cancellationToken,
            ("@conversation", conversationId),
            ("@user", senderUserId),
            ("@client_id", clientMessageId.ToString("D")),
            ("@message", message),
            ("@sent_at", sentAt));
        var messageId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));
        var recipientRows = await QueryTransactionAsync(connection, transaction, """
            SELECT user_id
            FROM conversation_members
            WHERE conversation_id = @conversation
              AND user_id <> @sender
              AND left_at IS NULL
            """, cancellationToken,
            ("@conversation", conversationId), ("@sender", senderUserId));
        var subject = Convert.ToString(accessRows[0]["subject"]) ?? "a conversation";
        foreach (var recipient in recipientRows)
        {
            await AddUserNotificationTransactionAsync(
                connection, transaction,
                Convert.ToInt64(recipient["user_id"], System.Globalization.CultureInfo.InvariantCulture),
                senderUserId, "message_received", "message", messageId, "New message",
                $"A participant sent a message in {subject}.", cancellationToken);
        }
        var savedRows = await QueryTransactionAsync(connection, transaction, """
            SELECT m.id, m.client_message_id, m.conversation_id, m.sender_user_id,
                   u.display_name AS sender_name,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS sender_role,
                   m.message_body, m.sent_at
            FROM messages m
            JOIN users u ON u.id = m.sender_user_id
            WHERE m.id = @id
            LIMIT 1
            """, cancellationToken, ("@id", messageId));
        await transaction.CommitAsync(cancellationToken);
        return new(ChatMessageWriteStatus.Created, ToChatMessage(savedRows[0]));
    }

    public async Task<SessionStatusUpdateResult> UpdateConnectionSessionAsync(
        long sessionId,
        long actorUserId,
        string nextStatus,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var linkedRequest = await ScalarTransactionAsync(connection, transaction, """
            SELECT mr.learning_request_id
            FROM session_match_recommendations smr
            JOIN match_recommendations mr ON mr.id = smr.match_recommendation_id
            WHERE smr.study_session_id = @session
            LIMIT 1
            """, cancellationToken, ("@session", sessionId));
        var learningRequestId = linkedRequest is null
            ? (long?)null
            : Convert.ToInt64(linkedRequest, System.Globalization.CultureInfo.InvariantCulture);
        var learningRequestStatus = learningRequestId.HasValue
            ? Convert.ToString(await ScalarTransactionAsync(
                connection,
                transaction,
                "SELECT request_status FROM learning_requests WHERE id = @request FOR UPDATE",
                cancellationToken,
                ("@request", learningRequestId.Value)))
            : null;

        string previousStatus;
        long creatorUserId;
        string participantStatus;
        string participantRole;
        long peerUserId;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ss.session_status, ss.created_by_user_id,
                       mine.participation_status, mine.participant_role,
                       (SELECT peer.user_id
                        FROM session_participants peer
                        WHERE peer.study_session_id = ss.id AND peer.user_id <> @actor
                        LIMIT 1) AS peer_user_id
                FROM study_sessions ss
                JOIN session_participants mine ON mine.study_session_id = ss.id AND mine.user_id = @actor
                WHERE ss.id = @session
                FOR UPDATE
                """;
            AddParameters(command, [("@actor", actorUserId), ("@session", sessionId)]);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return SessionStatusUpdateResult.NotFound;
            previousStatus = Convert.ToString(reader["session_status"]) ?? "";
            creatorUserId = Convert.ToInt64(reader["created_by_user_id"], System.Globalization.CultureInfo.InvariantCulture);
            participantStatus = Convert.ToString(reader["participation_status"]) ?? "";
            participantRole = Convert.ToString(reader["participant_role"]) ?? "";
            peerUserId = Convert.ToInt64(reader["peer_user_id"], System.Globalization.CultureInfo.InvariantCulture);
        }

        var validTransition = previousStatus switch
        {
            "requested" => nextStatus is "confirmed" or "cancelled",
            "confirmed" => nextStatus is "completed" or "cancelled" or "no_show",
            _ => false,
        };
        if (!validTransition)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SessionStatusUpdateResult.InvalidTransition;
        }
        if (previousStatus == "requested"
            && nextStatus == "confirmed"
            && (actorUserId == creatorUserId || participantStatus != "invited"))
        {
            await transaction.RollbackAsync(cancellationToken);
            return SessionStatusUpdateResult.InviteeResponseRequired;
        }
        if (nextStatus == "confirmed" && learningRequestId.HasValue)
        {
            if (learningRequestStatus is not ("open" or "claimed" or "matched"))
            {
                await transaction.RollbackAsync(cancellationToken);
                return SessionStatusUpdateResult.LearningRequestUnavailable;
            }
        }

        var changed = await ExecuteTransactionAsync(connection, transaction, """
            UPDATE study_sessions
            SET session_status = @status
            WHERE id = @session AND session_status = @previous
            """, cancellationToken,
            ("@status", nextStatus), ("@session", sessionId), ("@previous", previousStatus));
        if (changed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SessionStatusUpdateResult.InvalidTransition;
        }

        if (nextStatus == "confirmed")
        {
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE session_participants
                SET participation_status = 'accepted', joined_at = UTC_TIMESTAMP(3)
                WHERE study_session_id = @session AND user_id = @actor
                """, cancellationToken, ("@session", sessionId), ("@actor", actorUserId));
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE match_recommendations mr
                JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                SET mr.recommendation_status = 'accepted'
                WHERE smr.study_session_id = @session
                """, cancellationToken, ("@session", sessionId));
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE learning_requests lr
                JOIN match_recommendations mr ON mr.learning_request_id = lr.id
                JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                SET lr.request_status = 'matched'
                WHERE smr.study_session_id = @session AND lr.request_status IN ('open', 'claimed')
                """, cancellationToken, ("@session", sessionId));
            await AddUserNotificationTransactionAsync(
                connection, transaction, peerUserId, actorUserId, "session_confirmed",
                "session", sessionId, "Session accepted",
                "The learner accepted the session request.", cancellationToken);
            await AddAdminNotificationsTransactionAsync(
                connection, transaction, actorUserId, "session_confirmed",
                "session", sessionId, "Session accepted",
                "A learner accepted a tutor session request.", cancellationToken);
        }
        else if (nextStatus == "cancelled")
        {
            var nextParticipantStatus = previousStatus == "requested" && actorUserId != creatorUserId
                ? "declined"
                : "removed";
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE session_participants
                SET participation_status = @participant_status
                WHERE study_session_id = @session AND user_id = @actor
                """, cancellationToken,
                ("@participant_status", nextParticipantStatus), ("@session", sessionId), ("@actor", actorUserId));
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE match_recommendations mr
                JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                SET mr.recommendation_status = @recommendation_status
                WHERE smr.study_session_id = @session
                """, cancellationToken,
                ("@recommendation_status", previousStatus == "confirmed" || actorUserId == creatorUserId ? "withdrawn" : "declined"),
                ("@session", sessionId));
            if (previousStatus == "requested" && actorUserId != creatorUserId && participantRole == "tutee")
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    UPDATE match_recommendations mr
                    JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                    SET mr.declined_until = UTC_TIMESTAMP(3) + INTERVAL 2 MINUTE
                    WHERE smr.study_session_id = @session
                    """, cancellationToken, ("@session", sessionId));
            }

            var reopenRequest = previousStatus == "requested"
                ? """
                  UPDATE learning_requests lr
                  JOIN match_recommendations mr ON mr.learning_request_id = lr.id
                  JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                  SET lr.request_status = 'open'
                  WHERE smr.study_session_id = @session
                    AND lr.request_status IN ('claimed', 'matched')
                    AND NOT EXISTS (
                        SELECT 1
                        FROM match_recommendations other_mr
                        JOIN session_match_recommendations other_smr
                          ON other_smr.match_recommendation_id = other_mr.id
                        JOIN study_sessions other_ss
                          ON other_ss.id = other_smr.study_session_id
                        WHERE other_mr.learning_request_id = lr.id
                          AND other_ss.session_status = 'requested'
                    )
                    AND (
                        lr.keep_open_after_match = TRUE
                        OR NOT EXISTS (
                            SELECT 1
                            FROM match_recommendations accepted_mr
                            JOIN session_match_recommendations accepted_smr
                              ON accepted_smr.match_recommendation_id = accepted_mr.id
                            JOIN study_sessions accepted_ss
                              ON accepted_ss.id = accepted_smr.study_session_id
                            WHERE accepted_mr.learning_request_id = lr.id
                              AND accepted_ss.session_status = 'confirmed'
                        )
                    )
                  """
                : """
                  UPDATE learning_requests lr
                  JOIN match_recommendations mr ON mr.learning_request_id = lr.id
                  JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                  SET lr.request_status = 'open'
                  WHERE smr.study_session_id = @session
                    AND lr.request_status = 'matched'
                    AND NOT EXISTS (
                        SELECT 1
                        FROM match_recommendations other_mr
                        JOIN session_match_recommendations other_smr
                          ON other_smr.match_recommendation_id = other_mr.id
                        JOIN study_sessions other_ss
                          ON other_ss.id = other_smr.study_session_id
                        WHERE other_mr.learning_request_id = lr.id
                          AND other_ss.session_status IN ('requested', 'confirmed')
                    )
                  """;
            await ExecuteTransactionAsync(connection, transaction, reopenRequest, cancellationToken, ("@session", sessionId));

            var eventType = previousStatus == "requested" && actorUserId != creatorUserId && participantRole == "tutee"
                ? "session_declined"
                : "session_cancelled";
            var eventTitle = eventType == "session_declined" ? "Session request declined" : "Session cancelled";
            var eventSummary = eventType == "session_declined"
                ? "The learner declined the tutor's session request. New offers from this tutor are paused for two minutes."
                : "A participant cancelled the session.";
            await AddUserNotificationTransactionAsync(
                connection, transaction, peerUserId, actorUserId, eventType,
                "session", sessionId, eventTitle, eventSummary, cancellationToken);
            await AddAdminNotificationsTransactionAsync(
                connection, transaction, actorUserId, eventType,
                "session", sessionId, eventTitle, eventSummary, cancellationToken);
        }
        else if (nextStatus is "completed" or "no_show")
        {
            var eventType = nextStatus == "completed" ? "session_completed" : "session_no_show";
            var eventTitle = nextStatus == "completed" ? "Session completed" : "Session marked no-show";
            var eventSummary = nextStatus == "completed"
                ? "A participant marked the session as completed."
                : "A participant marked the session as a no-show.";
            await AddUserNotificationTransactionAsync(
                connection, transaction, peerUserId, actorUserId, eventType,
                "session", sessionId, eventTitle, eventSummary, cancellationToken);
            await AddAdminNotificationsTransactionAsync(
                connection, transaction, actorUserId, eventType,
                "session", sessionId, eventTitle, eventSummary, cancellationToken);
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO session_audits (actor_user_id, session_id, previous_status, next_status)
            VALUES (@actor, @session, @previous, @next)
            """, cancellationToken,
            ("@actor", actorUserId), ("@session", sessionId), ("@previous", previousStatus), ("@next", nextStatus));
        await transaction.CommitAsync(cancellationToken);
        return SessionStatusUpdateResult.Updated;
    }

    public async Task<SessionRescheduleResult> RescheduleConnectionSessionAsync(
        long sessionId,
        long actorUserId,
        DateTime requestedStartUtc,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var rows = await QueryTransactionAsync(connection, transaction, """
            SELECT ss.session_status, ss.created_at, ss.scheduled_start_utc,
                   ss.scheduled_end_utc, mine.participant_role
            FROM study_sessions ss
            JOIN session_participants mine
              ON mine.study_session_id = ss.id AND mine.user_id = @actor
            WHERE ss.id = @session
            FOR UPDATE
            """, cancellationToken, ("@actor", actorUserId), ("@session", sessionId));
        if (rows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SessionRescheduleResult.NotFound;
        }

        var row = rows[0];
        var sessionStatus = Convert.ToString(row["session_status"]) ?? "";
        var participantRole = Convert.ToString(row["participant_role"]) ?? "";
        var requestCreatedAtUtc = UtcDateTime(row["created_at"]);
        var currentStartUtc = UtcDateTime(row["scheduled_start_utc"]);
        var currentEndUtc = UtcDateTime(row["scheduled_end_utc"]);
        var nowUtc = DateTime.UtcNow;
        if (sessionStatus is not ("requested" or "confirmed")
            || !SessionReschedulePolicy.CanReschedule(
                participantRole,
                requestCreatedAtUtc,
                currentStartUtc,
                requestedStartUtc,
                nowUtc))
        {
            await transaction.RollbackAsync(cancellationToken);
            return SessionRescheduleResult.PolicyDenied;
        }

        var requestedEndUtc = requestedStartUtc + (currentEndUtc - currentStartUtc);
        var changed = await ExecuteTransactionAsync(connection, transaction, """
            UPDATE study_sessions
            SET scheduled_start_utc = @start, scheduled_end_utc = @end
            WHERE id = @session AND session_status = @status
            """, cancellationToken,
            ("@start", requestedStartUtc),
            ("@end", requestedEndUtc),
            ("@session", sessionId),
            ("@status", sessionStatus));
        if (changed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return SessionRescheduleResult.PolicyDenied;
        }

        await transaction.CommitAsync(cancellationToken);
        return SessionRescheduleResult.Updated;
    }

    public async Task SetAnalyticsConsentAsync(
        long userId,
        string consentVersion,
        bool consented,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ScalarTransactionAsync(connection, transaction,
            "SELECT id FROM users WHERE id = @user FOR UPDATE", cancellationToken, ("@user", userId));

        if (consented)
        {
            var activeConsent = Convert.ToInt32(await ScalarTransactionAsync(connection, transaction, """
                SELECT COUNT(*) FROM research_consents
                WHERE user_id = @user AND consent_type = 'phase2_usage_analytics'
                  AND withdrawn_at IS NULL
                """, cancellationToken, ("@user", userId))) > 0;
            if (!activeConsent)
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO research_consents (user_id, consent_type, consent_version)
                    VALUES (@user, 'phase2_usage_analytics', @version)
                    """, cancellationToken, ("@user", userId), ("@version", consentVersion));
            }
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO research_participants (user_id, participant_key)
                VALUES (@user, UUID())
                ON DUPLICATE KEY UPDATE withdrawn_at = NULL
                """, cancellationToken, ("@user", userId));
        }
        else
        {
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE research_consents
                SET withdrawn_at = UTC_TIMESTAMP(3)
                WHERE user_id = @user AND consent_type = 'phase2_usage_analytics'
                  AND withdrawn_at IS NULL
                """, cancellationToken, ("@user", userId));
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE research_participants
                SET withdrawn_at = UTC_TIMESTAMP(3)
                WHERE user_id = @user AND withdrawn_at IS NULL
                """, cancellationToken, ("@user", userId));
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<PalsAccountSummary?> UpdateAccountAsync(
        long actorUserId,
        long targetUserId,
        string? accountStatus,
        IReadOnlyCollection<string>? roles,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var target = await QueryTransactionAsync(connection, transaction, """
            SELECT deletion_requested_at, anonymized_at
            FROM users
            WHERE id = @target
            LIMIT 1
            FOR UPDATE
            """, cancellationToken, ("@target", targetUserId));
        if (target.Count == 0
            || target[0]["deletion_requested_at"] is not null
            || target[0]["anonymized_at"] is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        if (accountStatus is not null)
            await ExecuteTransactionAsync(connection, transaction, "UPDATE users SET account_status = @status WHERE id = @target", cancellationToken, ("@status", accountStatus), ("@target", targetUserId));

        if (roles is not null)
        {
            await ExecuteTransactionAsync(connection, transaction, """
                DELETE ur FROM user_roles ur
                JOIN roles r ON r.id = ur.role_id
                WHERE ur.user_id = @target AND r.role_key IN ('tutor', 'tutee')
                """, cancellationToken, ("@target", targetUserId));
            foreach (var role in roles)
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO roles (role_key, description) VALUES (@role, @description)
                    ON DUPLICATE KEY UPDATE description = VALUES(description)
                    """, cancellationToken, ("@role", role), ("@description", $"{role} PALs participant"));
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO user_roles (user_id, role_id)
                    SELECT @target, id FROM roles WHERE role_key = @role
                    ON DUPLICATE KEY UPDATE user_id = VALUES(user_id)
                    """, cancellationToken, ("@target", targetUserId), ("@role", role));
            }
        }

        var details = JsonSerializer.Serialize(new { accountStatus, roles });
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@actor, @target, 'account_updated', @details)
            """, cancellationToken,
            ("@actor", actorUserId), ("@target", targetUserId), ("@details", details));
        await transaction.CommitAsync(cancellationToken);
        return await FindAccountSummaryAsync(targetUserId, cancellationToken);
    }

    public Task<int> RecordAccountEmailSentAsync(
        long actorUserId,
        long targetUserId,
        CancellationToken cancellationToken) =>
        ExecuteAsync("""
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@actor, @target, 'account_email_sent', JSON_OBJECT('delivery', 'ses'))
            """, cancellationToken, ("@actor", actorUserId), ("@target", targetUserId));

    public Task<int> TouchUserLastActivityAsync(long userId, CancellationToken cancellationToken) =>
        ExecuteAsync("""
            UPDATE users
            SET last_activity_at = UTC_TIMESTAMP(3)
            WHERE id = @user AND account_status = 'active'
              AND (last_activity_at IS NULL
                   OR last_activity_at <= DATE_SUB(UTC_TIMESTAMP(3), INTERVAL 1 MINUTE))
            """, cancellationToken, ("@user", userId));

    public async Task<UserDeletionChallengeResult> CreateUserDeletionChallengeAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken)
    {
        if (actorUserId <= 0 || targetUserId <= 0 || tokenHash.Length != 32)
            return new UserDeletionChallengeResult(UserDeletionMutationStatus.InvalidState);

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var target = await QueryTransactionAsync(connection, transaction, """
            SELECT u.account_status, u.deletion_requested_at, u.anonymized_at,
                   EXISTS (
                       SELECT 1
                       FROM user_roles ur
                       JOIN roles r ON r.id = ur.role_id
                       WHERE ur.user_id = u.id AND r.role_key IN ('admin', 'developer')
                   ) AS is_privileged
            FROM users u
            WHERE u.id = @target
            LIMIT 1
            FOR UPDATE
            """, cancellationToken, ("@target", targetUserId));
        if (target.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new UserDeletionChallengeResult(UserDeletionMutationStatus.NotFound);
        }

        var account = target[0];
        if (account["anonymized_at"] is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new UserDeletionChallengeResult(UserDeletionMutationStatus.AlreadyFinalized);
        }
        if (Convert.ToBoolean(account["is_privileged"], System.Globalization.CultureInfo.InvariantCulture))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new UserDeletionChallengeResult(UserDeletionMutationStatus.ProtectedAccount);
        }
        if (account["deletion_requested_at"] is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new UserDeletionChallengeResult(UserDeletionMutationStatus.AlreadyScheduled);
        }
        if (!string.Equals(Convert.ToString(account["account_status"]), "active", StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new UserDeletionChallengeResult(UserDeletionMutationStatus.InvalidState);
        }

        await ExecuteTransactionAsync(connection, transaction, """
            DELETE FROM user_deletion_challenges
            WHERE actor_user_id = @actor AND target_user_id = @target
            """, cancellationToken, ("@actor", actorUserId), ("@target", targetUserId));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO user_deletion_challenges
                (token_hash, actor_user_id, target_user_id, created_at, expires_at)
            VALUES
                (@hash, @actor, @target, UTC_TIMESTAMP(3), DATE_ADD(UTC_TIMESTAMP(3), INTERVAL 2 MINUTE))
            """, cancellationToken,
            ("@hash", tokenHash), ("@actor", actorUserId), ("@target", targetUserId));
        var created = await QueryTransactionAsync(connection, transaction, """
            SELECT created_at, expires_at
            FROM user_deletion_challenges
            WHERE token_hash = @hash
            LIMIT 1
            """, cancellationToken, ("@hash", tokenHash));
        await transaction.CommitAsync(cancellationToken);

        return new UserDeletionChallengeResult(
            UserDeletionMutationStatus.Started,
            ToUtcDateTimeOffset(created[0]["created_at"]),
            ToUtcDateTimeOffset(created[0]["expires_at"]));
    }

    public async Task<UserDeletionMutationStatus> ConfirmUserDeletionAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken)
    {
        if (actorUserId <= 0 || targetUserId <= 0 || tokenHash.Length != 32)
            return UserDeletionMutationStatus.InvalidChallenge;

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var challenge = await QueryTransactionAsync(connection, transaction, """
            SELECT created_at, expires_at
            FROM user_deletion_challenges
            WHERE token_hash = @hash AND actor_user_id = @actor AND target_user_id = @target
            LIMIT 1
            FOR UPDATE
            """, cancellationToken,
            ("@hash", tokenHash), ("@actor", actorUserId), ("@target", targetUserId));
        if (challenge.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.InvalidChallenge;
        }

        var now = ToUtcDateTimeOffset(await ScalarTransactionAsync(
            connection,
            transaction,
            "SELECT UTC_TIMESTAMP(3)",
            cancellationToken));
        var challengeCreatedAt = ToUtcDateTimeOffset(challenge[0]["created_at"]);
        var challengeExpiresAt = ToUtcDateTimeOffset(challenge[0]["expires_at"]);
        if (challengeExpiresAt <= now)
        {
            await ExecuteTransactionAsync(connection, transaction,
                "DELETE FROM user_deletion_challenges WHERE token_hash = @hash",
                cancellationToken, ("@hash", tokenHash));
            await transaction.CommitAsync(cancellationToken);
            return UserDeletionMutationStatus.InvalidChallenge;
        }
        if (challengeCreatedAt.AddSeconds(10) > now)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.TooSoon;
        }

        var target = await QueryTransactionAsync(connection, transaction, """
            SELECT u.account_status, u.deletion_requested_at, u.anonymized_at,
                   EXISTS (
                       SELECT 1
                       FROM user_roles ur
                       JOIN roles r ON r.id = ur.role_id
                       WHERE ur.user_id = u.id AND r.role_key IN ('admin', 'developer')
                   ) AS is_privileged
            FROM users u
            WHERE u.id = @target
            LIMIT 1
            FOR UPDATE
            """, cancellationToken, ("@target", targetUserId));
        if (target.Count == 0)
        {
            await ExecuteTransactionAsync(connection, transaction,
                "DELETE FROM user_deletion_challenges WHERE token_hash = @hash",
                cancellationToken, ("@hash", tokenHash));
            await transaction.CommitAsync(cancellationToken);
            return UserDeletionMutationStatus.NotFound;
        }

        var account = target[0];
        var status = UserDeletionMutationStatus.Completed;
        if (account["anonymized_at"] is not null)
            status = UserDeletionMutationStatus.AlreadyFinalized;
        else if (Convert.ToBoolean(account["is_privileged"], System.Globalization.CultureInfo.InvariantCulture))
            status = UserDeletionMutationStatus.ProtectedAccount;
        else if (account["deletion_requested_at"] is not null)
            status = UserDeletionMutationStatus.AlreadyScheduled;
        else if (!string.Equals(Convert.ToString(account["account_status"]), "active", StringComparison.Ordinal))
            status = UserDeletionMutationStatus.InvalidState;

        if (status != UserDeletionMutationStatus.Completed)
        {
            await ExecuteTransactionAsync(connection, transaction,
                "DELETE FROM user_deletion_challenges WHERE token_hash = @hash",
                cancellationToken, ("@hash", tokenHash));
            await transaction.CommitAsync(cancellationToken);
            return status;
        }

        var changed = await ExecuteTransactionAsync(connection, transaction, """
            UPDATE users
            SET account_status = 'disabled',
                deletion_requested_at = UTC_TIMESTAMP(3),
                deletion_requested_by_user_id = @actor
            WHERE id = @target AND account_status = 'active'
              AND deletion_requested_at IS NULL AND anonymized_at IS NULL
            """, cancellationToken, ("@actor", actorUserId), ("@target", targetUserId));
        if (changed != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.InvalidState;
        }

        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM web_sessions WHERE JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Id')) = @user",
            cancellationToken,
            ("@user", targetUserId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@actor, @target, 'account_deletion_scheduled', JSON_OBJECT('retentionDays', 30))
            """, cancellationToken, ("@actor", actorUserId), ("@target", targetUserId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM user_deletion_challenges WHERE token_hash = @hash",
            cancellationToken, ("@hash", tokenHash));
        await transaction.CommitAsync(cancellationToken);
        return UserDeletionMutationStatus.Completed;
    }

    public Task<int> CancelUserDeletionChallengeAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken) =>
        ExecuteAsync("""
            DELETE FROM user_deletion_challenges
            WHERE token_hash = @hash AND actor_user_id = @actor AND target_user_id = @target
            """, cancellationToken,
            ("@hash", tokenHash), ("@actor", actorUserId), ("@target", targetUserId));

    public async Task<UserDeletionMutationStatus> RestoreUserDeletionAsync(
        long actorUserId,
        long targetUserId,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var target = await QueryTransactionAsync(connection, transaction, """
            SELECT deletion_requested_at, anonymized_at,
                   deletion_requested_at <= DATE_SUB(UTC_TIMESTAMP(3), INTERVAL 30 DAY) AS recovery_expired
            FROM users
            WHERE id = @target
            LIMIT 1
            FOR UPDATE
            """, cancellationToken, ("@target", targetUserId));
        if (target.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.NotFound;
        }
        if (target[0]["anonymized_at"] is not null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.AlreadyFinalized;
        }
        if (target[0]["recovery_expired"] is not null
            && Convert.ToBoolean(target[0]["recovery_expired"], System.Globalization.CultureInfo.InvariantCulture))
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.RecoveryExpired;
        }
        if (target[0]["deletion_requested_at"] is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.InvalidState;
        }

        var changed = await ExecuteTransactionAsync(connection, transaction, """
            UPDATE users
            SET account_status = 'active',
                deletion_requested_at = NULL,
                deletion_requested_by_user_id = NULL
            WHERE id = @target AND anonymized_at IS NULL
              AND deletion_requested_at > DATE_SUB(UTC_TIMESTAMP(3), INTERVAL 30 DAY)
            """, cancellationToken, ("@target", targetUserId));
        if (changed != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return UserDeletionMutationStatus.RecoveryExpired;
        }
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@actor, @target, 'account_deletion_cancelled', JSON_OBJECT())
            """, cancellationToken, ("@actor", actorUserId), ("@target", targetUserId));
        await transaction.CommitAsync(cancellationToken);
        return UserDeletionMutationStatus.Completed;
    }

    public async Task<int> AnonymizeExpiredDeletionRequestsAsync(CancellationToken cancellationToken)
    {
        var candidates = await QueryAsync("""
            SELECT id
            FROM users
            WHERE account_status = 'disabled'
              AND deletion_requested_at <= DATE_SUB(UTC_TIMESTAMP(3), INTERVAL 30 DAY)
              AND anonymized_at IS NULL
            ORDER BY deletion_requested_at, id
            LIMIT 50
            """, cancellationToken);
        var anonymized = 0;
        foreach (var candidate in candidates)
        {
            var userId = Convert.ToInt64(candidate["id"], System.Globalization.CultureInfo.InvariantCulture);
            if (await AnonymizeExpiredDeletionRequestAsync(userId, cancellationToken))
                anonymized++;
        }
        return anonymized;
    }

    private async Task<bool> AnonymizeExpiredDeletionRequestAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var rows = await QueryTransactionAsync(connection, transaction, """
            SELECT deletion_requested_by_user_id
            FROM users
            WHERE id = @user AND account_status = 'disabled'
              AND deletion_requested_at <= DATE_SUB(UTC_TIMESTAMP(3), INTERVAL 30 DAY)
              AND anonymized_at IS NULL
            LIMIT 1
            FOR UPDATE
            """, cancellationToken, ("@user", userId));
        if (rows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var actorUserId = rows[0]["deletion_requested_by_user_id"] is null
            ? userId
            : Convert.ToInt64(rows[0]["deletion_requested_by_user_id"], System.Globalization.CultureInfo.InvariantCulture);
        var tombstoneEmail = $"deleted-user-{userId}@anonymous.invalid";
        var tombstoneSubject = $"anonymized-user-{userId}";

        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM web_sessions WHERE JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Id')) = @user",
            cancellationToken,
            ("@user", userId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM identity_users WHERE pal_user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM auth_identities WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM auth_attempts WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM admin_credentials WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM student_profiles WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM user_subject_preferences WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM tutor_subjects WHERE tutor_user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM availability_slots WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction, """
            UPDATE learning_requests
            SET requested_help = NULL,
                request_status = CASE WHEN request_status = 'open' THEN 'cancelled' ELSE request_status END
            WHERE tutee_user_id = @user
            """, cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction, """
            UPDATE research_participants
            SET withdrawn_at = UTC_TIMESTAMP(3)
            WHERE user_id = @user AND withdrawn_at IS NULL
            """, cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM user_deletion_challenges WHERE actor_user_id = @user OR target_user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM user_roles WHERE user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction, """
            UPDATE users
            SET email = @email,
                display_name = 'Deleted user',
                external_subject = @subject,
                school_id = NULL,
                terms_version = NULL,
                terms_accepted_at = NULL,
                last_activity_at = NULL,
                anonymized_at = UTC_TIMESTAMP(3)
            WHERE id = @user AND anonymized_at IS NULL
            """, cancellationToken,
            ("@email", tombstoneEmail), ("@subject", tombstoneSubject), ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@actor, @target, 'account_anonymized', JSON_OBJECT('retentionDays', 30))
            """, cancellationToken, ("@actor", actorUserId), ("@target", userId));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<UserReportCreateResult> CreateUserReportAsync(
        long reporterUserId,
        long reportedUserId,
        long? conversationId,
        long? messageId,
        string offenseCode,
        string? details,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var accounts = await QueryTransactionAsync(connection, transaction, """
            SELECT id FROM users
            WHERE id IN (@reporter, @target)
            ORDER BY id
            FOR UPDATE
            """, cancellationToken,
            ("@reporter", reporterUserId),
            ("@target", reportedUserId));
        if (accounts.Count != 2)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(UserReportCreateStatus.TargetNotFound, null);
        }

        var recentReports = Convert.ToInt32(
            await ScalarTransactionAsync(connection, transaction, """
                SELECT COUNT(*)
                FROM user_reports
                WHERE reporter_user_id = @reporter
                  AND created_at >= UTC_TIMESTAMP(3) - INTERVAL 10 MINUTE
                """, cancellationToken, ("@reporter", reporterUserId)),
            System.Globalization.CultureInfo.InvariantCulture);
        if (recentReports >= 5)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(UserReportCreateStatus.RateLimited, null);
        }

        if (conversationId.HasValue)
        {
            var membershipCount = Convert.ToInt32(
                await ScalarTransactionAsync(connection, transaction, """
                    SELECT COUNT(*)
                    FROM conversation_members reporter
                    JOIN conversation_members target
                      ON target.conversation_id = reporter.conversation_id
                    WHERE reporter.conversation_id = @conversation
                      AND reporter.user_id = @reporter
                      AND target.user_id = @target
                    """, cancellationToken,
                    ("@conversation", conversationId.Value),
                    ("@reporter", reporterUserId),
                    ("@target", reportedUserId)),
                System.Globalization.CultureInfo.InvariantCulture);
            if (membershipCount == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new(UserReportCreateStatus.InvalidContext, null);
            }
        }
        else if (messageId.HasValue)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(UserReportCreateStatus.InvalidContext, null);
        }

        if (messageId.HasValue)
        {
            var messageCount = Convert.ToInt32(
                await ScalarTransactionAsync(connection, transaction, """
                    SELECT COUNT(*)
                    FROM messages
                    WHERE id = @message
                      AND conversation_id = @conversation
                      AND sender_user_id = @target
                      AND moderation_status = 'visible'
                    """, cancellationToken,
                    ("@message", messageId.Value),
                    ("@conversation", conversationId!.Value),
                    ("@target", reportedUserId)),
                System.Globalization.CultureInfo.InvariantCulture);
            if (messageCount == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new(UserReportCreateStatus.InvalidContext, null);
            }
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO user_reports
                (reporter_user_id, reported_user_id, conversation_id, message_id, offense_code, details)
            VALUES
                (@reporter, @target, @conversation, @message, @offense, @details)
            """, cancellationToken,
            ("@reporter", reporterUserId),
            ("@target", reportedUserId),
            ("@conversation", conversationId),
            ("@message", messageId),
            ("@offense", offenseCode),
            ("@details", details));
        var reportId = Convert.ToInt64(
            await ScalarTransactionAsync(connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
        await transaction.CommitAsync(cancellationToken);
        return new(UserReportCreateStatus.Created, reportId);
    }

    public async Task<IReadOnlyList<Dictionary<string, object?>>> ListUserReportsForDeveloperAsync(
        CancellationToken cancellationToken) =>
        await QueryAsync("""
            SELECT r.id, r.reporter_user_id, reporter.display_name AS reporter_name,
                   reporter.email AS reporter_email, r.reported_user_id,
                   target.display_name AS reported_user_name, target.email AS reported_user_email,
                   target.account_status AS account_status, r.conversation_id, r.message_id,
                   r.offense_code, r.details, r.status, r.created_at, r.reviewed_at,
                   DATE_FORMAT(mute.muted_until, '%Y-%m-%dT%H:%i:%sZ') AS muted_until
            FROM user_reports r
            JOIN users reporter ON reporter.id = r.reporter_user_id
            JOIN users target ON target.id = r.reported_user_id
            LEFT JOIN user_chat_mutes mute
              ON mute.user_id = target.id AND mute.muted_until > UTC_TIMESTAMP(3)
            ORDER BY CASE r.status WHEN 'open' THEN 0 ELSE 1 END, r.created_at DESC
            LIMIT 500
            """, cancellationToken);

    public async Task<Dictionary<string, object?>?> GetReportedUserProfileAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT u.id, u.display_name, u.email, u.account_status,
                   profile.grade_level, profile.section, profile.strand, profile.bio,
                   (
                       SELECT GROUP_CONCAT(subject.name ORDER BY subject.name SEPARATOR ', ')
                       FROM user_subject_preferences preference
                       JOIN subjects subject ON subject.id = preference.subject_id
                       WHERE preference.user_id = u.id
                   ) AS subjects
            FROM users u
            LEFT JOIN student_profiles profile ON profile.user_id = u.id
            WHERE u.id = @user
            LIMIT 1
            """, cancellationToken, ("@user", userId));
        return rows.FirstOrDefault();
    }

    public async Task<PalsUserManagementProfile?> GetUserManagementProfileAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        // Developer account-management profiles carry the dummy-account flag.
        var account = await FindAccountSummaryAsync(userId, cancellationToken);
        if (account is null) return null;

        var details = await QueryAsync("""
            SELECT created_at, last_activity_at, deletion_requested_at, anonymized_at
            FROM users
            WHERE id = @user
            LIMIT 1
            """, cancellationToken, ("@user", userId));
        if (details.Count == 0) return null;

        var requests = await QueryAsync("""
            SELECT request.id, subject.name AS subject, topic.name AS topic,
                   request.request_status, request.preferred_format,
                   request.requested_help, request.created_at
            FROM learning_requests request
            JOIN subjects subject ON subject.id = request.subject_id
            LEFT JOIN topics topic ON topic.id = request.topic_id
            WHERE request.tutee_user_id = @user
            ORDER BY request.created_at DESC, request.id DESC
            LIMIT 25
            """, cancellationToken, ("@user", userId));

        var detail = details[0];
        return new PalsUserManagementProfile(
            account.Id,
            account.Email,
            account.DisplayName,
            account.Status,
            account.Roles,
            account.IsDummy,
            ToUtcDateTimeOffset(detail["created_at"]),
            ToNullableUtcDateTimeOffset(detail["last_activity_at"]),
            ToNullableUtcDateTimeOffset(detail["deletion_requested_at"]),
            ToNullableUtcDateTimeOffset(detail["anonymized_at"]),
            requests.Select(request => new PalsRecentLearningRequest(
                Convert.ToInt64(request["id"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(request["subject"]) ?? "",
                Convert.ToString(request["topic"]),
                Convert.ToString(request["request_status"]) ?? "",
                Convert.ToString(request["preferred_format"]) ?? "",
                Convert.ToString(request["requested_help"]),
                ToUtcDateTimeOffset(request["created_at"]))).ToArray());
    }

    public async Task<bool> ReviewUserReportAsync(
        long reportId,
        long reviewerUserId,
        CancellationToken cancellationToken)
    {
        var changed = await ExecuteAsync("""
            UPDATE user_reports
            SET status = 'reviewed', reviewer_user_id = @reviewer, reviewed_at = UTC_TIMESTAMP(3)
            WHERE id = @id AND status = 'open'
            """, cancellationToken,
            ("@reviewer", reviewerUserId),
            ("@id", reportId));
        if (changed > 0) return true;
        var exists = await ScalarAsync(
            "SELECT EXISTS(SELECT 1 FROM user_reports WHERE id = @id)",
            cancellationToken,
            ("@id", reportId));
        return Convert.ToInt32(exists, System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    public async Task<bool> SetUserChatMuteAsync(
        long userId,
        long actorUserId,
        long reportId,
        bool muted,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var target = await QueryTransactionAsync(connection, transaction, """
            SELECT reported_user_id FROM user_reports WHERE id = @report LIMIT 1 FOR UPDATE
            """, cancellationToken, ("@report", reportId));
        if (target.Count == 0
            || Convert.ToInt64(target[0]["reported_user_id"], System.Globalization.CultureInfo.InvariantCulture) != userId)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var targetExists = await ScalarTransactionAsync(
            connection,
            transaction,
            """
            SELECT EXISTS(
                SELECT 1
                FROM users u
                WHERE u.id = @user
                  AND NOT EXISTS (
                      SELECT 1
                      FROM user_roles ur
                      JOIN roles r ON r.id = ur.role_id
                      WHERE ur.user_id = u.id AND r.role_key IN ('admin', 'developer')
                  )
            )
            """,
            cancellationToken,
            ("@user", userId));
        if (Convert.ToInt32(targetExists, System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        int changed;
        if (muted)
        {
            changed = await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO user_chat_mutes (user_id, muted_by_user_id, source_report_id, muted_until)
                VALUES (@user, @actor, @report, DATE_ADD(UTC_TIMESTAMP(3), INTERVAL 24 HOUR))
                ON DUPLICATE KEY UPDATE
                    muted_by_user_id = VALUES(muted_by_user_id),
                    source_report_id = VALUES(source_report_id),
                    muted_until = VALUES(muted_until),
                    created_at = UTC_TIMESTAMP(3)
                """, cancellationToken,
                ("@user", userId),
                ("@actor", actorUserId),
                ("@report", reportId));
        }
        else
        {
            changed = await ExecuteTransactionAsync(
                connection,
                transaction,
                "DELETE FROM user_chat_mutes WHERE user_id = @user",
                cancellationToken,
                ("@user", userId));
        }

        if (changed > 0)
        {
            var details = JsonSerializer.Serialize(new { reportId, action = muted ? "mute_24h" : "unmute" });
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
                VALUES (@actor, @target, @action, @details)
                """, cancellationToken,
                ("@actor", actorUserId),
                ("@target", userId),
                ("@action", muted ? "chat_muted" : "chat_unmuted"),
                ("@details", details));
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<DateTime?> GetActiveChatMuteUntilAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        var value = await ScalarAsync("""
            SELECT muted_until
            FROM user_chat_mutes
            WHERE user_id = @user AND muted_until > UTC_TIMESTAMP(3)
            """, cancellationToken, ("@user", userId));
        return value is null or DBNull ? null : UtcDateTime(value);
    }

    public async Task<IReadOnlyList<Dictionary<string, object?>>> ListPagesAsync(CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT id, page_key, title, route, is_enabled, show_in_navigation, allowed_roles
            FROM platform_pages
            ORDER BY id
            """, cancellationToken);
        return rows.Select(SafePage).ToArray();
    }

    public async Task<Dictionary<string, object?>?> UpdatePageAsync(
        long actorUserId,
        long pageId,
        string? title,
        bool? enabled,
        bool? showInNavigation,
        IReadOnlyCollection<string>? allowedRoles,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var changed = await ExecuteTransactionAsync(connection, transaction, """
            UPDATE platform_pages
            SET title = COALESCE(@title, title),
                is_enabled = COALESCE(@enabled, is_enabled),
                show_in_navigation = COALESCE(@navigation, show_in_navigation),
                allowed_roles = COALESCE(@roles, allowed_roles),
                updated_at = CURRENT_TIMESTAMP(3)
            WHERE id = @id
            """, cancellationToken,
            ("@title", string.IsNullOrWhiteSpace(title) ? null : title.Trim()),
            ("@enabled", enabled),
            ("@navigation", showInNavigation),
            ("@roles", allowedRoles is null ? null : JsonSerializer.Serialize(allowedRoles)),
            ("@id", pageId));
        if (changed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        var details = JsonSerializer.Serialize(new { title, enabled, showInNavigation, allowedRoles });
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO platform_page_audits (actor_user_id, page_id, audit_action, details)
            VALUES (@actor, @page, 'page_updated', @details)
            """, cancellationToken,
            ("@actor", actorUserId), ("@page", pageId), ("@details", details));
        await transaction.CommitAsync(cancellationToken);

        var rows = await QueryAsync("""
            SELECT id, page_key, title, route, is_enabled, show_in_navigation, allowed_roles
            FROM platform_pages WHERE id = @id LIMIT 1
            """, cancellationToken, ("@id", pageId));
        return rows.Count == 0 ? null : SafePage(rows[0]);
    }

    public async Task<long> ProvisionStudentAsync(string email, CancellationToken cancellationToken)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var schoolId = DummyAccountRules.SchoolIdFromEmail(normalizedEmail);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO roles (role_key, description) VALUES ('student', 'Student using PALs')
            ON DUPLICATE KEY UPDATE description = VALUES(description)
            """, cancellationToken);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO users (external_subject, email, display_name, school_id, account_status, terms_version, terms_accepted_at)
            VALUES (@subject, @email, @display_name, @school_id, 'active', NULL, NULL)
            ON DUPLICATE KEY UPDATE
              id = LAST_INSERT_ID(id),
              school_id = COALESCE(school_id, VALUES(school_id)),
              terms_accepted_at = IF(terms_version = 'development', NULL, terms_accepted_at),
              terms_version = IF(terms_version = 'development', NULL, terms_version),
              account_status = IF(account_status = 'pending', 'active', account_status),
              updated_at = CURRENT_TIMESTAMP(3)
            """, cancellationToken,
            ("@subject", $"local:{normalizedEmail}"),
            ("@email", normalizedEmail),
            ("@display_name", DummyAccountRules.DisplayNameFromEmail(email)),
            ("@school_id", schoolId));
        var userId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO user_roles (user_id, role_id)
            SELECT @user_id, id FROM roles WHERE role_key = 'student'
            AND NOT EXISTS (SELECT 1 FROM user_roles WHERE user_id = @user_id AND role_id = roles.id)
            """, cancellationToken, ("@user_id", userId));
        await transaction.CommitAsync(cancellationToken);
        return userId;
    }

    public async Task<PalsUser?> FindActiveDummyByEmailAsync(string email, CancellationToken cancellationToken)
    {
        // Dummy sign-in lookup accepts only active, unexpired dummy accounts.
        if (!email.StartsWith("dummy.", StringComparison.OrdinalIgnoreCase)) return null;
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status, u.school_id,
                   u.is_dummy, u.dummy_expires_at,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id
                             ORDER BY CASE WHEN u.is_dummy THEN FIELD(r.role_key, 'student', 'tutor', 'tutee', 'admin', 'developer')
                                           ELSE FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') END
                             LIMIT 1), 'student')
                   AS role_key
            FROM users u
            WHERE u.email = @email
              AND u.is_dummy = TRUE
              AND u.account_status = 'active'
              AND u.dummy_expires_at > UTC_TIMESTAMP(3)
            LIMIT 1
            """, cancellationToken, ("@email", email.Trim().ToLowerInvariant()));
        return rows.Count == 0 ? null : ToPalsUser(rows[0]);
    }

    public async Task<DummyAccountCreateStatus> CreateDummyAccountAsync(
        string dummyId,
        string displayName,
        IReadOnlyList<string> roles,
        CancellationToken cancellationToken)
    {
        // Creates a short-lived dummy account with its requested test roles.
        var email = DummyAccountRules.EmailFromId(dummyId);
        var schoolId = $"02000{dummyId}";
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var existing = await QueryTransactionAsync(connection, transaction, """
            SELECT id, is_dummy FROM users
            WHERE email = @email OR school_id = @school_id
            LIMIT 1 FOR UPDATE
            """, cancellationToken,
            ("@email", email),
            ("@school_id", schoolId));
        if (existing.Count > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Convert.ToBoolean(existing[0]["is_dummy"], System.Globalization.CultureInfo.InvariantCulture)
                ? DummyAccountCreateStatus.AlreadyExists
                : DummyAccountCreateStatus.Conflict;
        }

        long? verifiedSubjectId = null;
        if (roles.Contains("tutor", StringComparer.Ordinal))
        {
            var subject = await ScalarTransactionAsync(
                connection,
                transaction,
                "SELECT id FROM subjects WHERE is_active = TRUE ORDER BY id LIMIT 1 FOR UPDATE",
                cancellationToken);
            if (subject is null or DBNull)
            {
                await transaction.RollbackAsync(cancellationToken);
                return DummyAccountCreateStatus.NoTutorSubject;
            }
            verifiedSubjectId = Convert.ToInt64(subject, System.Globalization.CultureInfo.InvariantCulture);
        }

        foreach (var role in roles)
        {
            var description = role switch
            {
                "student" => "Student using PALs",
                "tutor" => "Student available to tutor peers",
                "tutee" => "Student seeking peer learning support",
                "admin" => "Platform administrators",
                _ => throw new InvalidOperationException("Dummy account role was not validated."),
            };
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO roles (role_key, description)
                VALUES (@role, @description)
                ON DUPLICATE KEY UPDATE description = VALUES(description)
                """, cancellationToken,
                ("@role", role),
                ("@description", description));
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO users
                (external_subject, email, display_name, school_id, is_dummy, dummy_expires_at,
                 account_status, terms_version, terms_accepted_at)
            VALUES
                (@subject, @email, @display_name, @school_id, TRUE,
                 DATE_ADD(UTC_TIMESTAMP(3), INTERVAL 30 DAY),
                 'active', 'dummy-account', UTC_TIMESTAMP(3))
            """, cancellationToken,
            ("@subject", $"local:{email}"),
            ("@email", email),
            ("@display_name", displayName),
            ("@school_id", schoolId));
        var userId = Convert.ToInt64(await ScalarTransactionAsync(
            connection, transaction, "SELECT LAST_INSERT_ID()", cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);

        foreach (var role in roles)
        {
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO user_roles (user_id, role_id)
                SELECT @user, id FROM roles WHERE role_key = @role
                """, cancellationToken,
                ("@user", userId),
                ("@role", role));
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO student_profiles
                (user_id, grade_level, strand, section, timezone, profile_completed_at)
            VALUES (@user, 12, 'STEM', 'DUMMY', 'Asia/Manila', UTC_TIMESTAMP(3))
            """, cancellationToken, ("@user", userId));

        if (verifiedSubjectId.HasValue)
        {
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO tutor_subjects
                    (tutor_user_id, subject_id, proficiency_level, verification_status)
                VALUES (@user, @subject, 3, 'verified')
                """, cancellationToken,
                ("@user", userId),
                ("@subject", verifiedSubjectId.Value));
        }

        await transaction.CommitAsync(cancellationToken);
        return DummyAccountCreateStatus.Created;
    }

    public async Task<IReadOnlyList<DummyAccountSummary>> ListDummyAccountsAsync(
        CancellationToken cancellationToken)
    {
        // Dummy-account administration listing includes each account's expiry status.
        var rows = await QueryAsync("""
            SELECT u.email, u.display_name, u.school_id, u.account_status,
                   u.created_at, u.dummy_expires_at,
                   COALESCE(u.dummy_expires_at <= UTC_TIMESTAMP(3), TRUE) AS is_expired,
                   GROUP_CONCAT(DISTINCT r.role_key ORDER BY r.role_key SEPARATOR ',') AS role_keys
            FROM users u
            LEFT JOIN user_roles ur ON ur.user_id = u.id
            LEFT JOIN roles r ON r.id = ur.role_id
            WHERE u.is_dummy = TRUE
            GROUP BY u.id, u.email, u.display_name, u.school_id, u.account_status,
                     u.created_at, u.dummy_expires_at
            ORDER BY u.created_at DESC
            """, cancellationToken);
        return rows.Select(row =>
        {
            var roleKeys = (Convert.ToString(row["role_keys"]) ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var email = Convert.ToString(row["email"]) ?? "";
            return new DummyAccountSummary(
                email.Split('@')[0].Split('.').LastOrDefault() ?? "",
                email,
                Convert.ToString(row["display_name"]) ?? "",
                Convert.ToString(row["school_id"]) ?? "",
                Convert.ToString(row["account_status"]) ?? "",
                roleKeys,
                Convert.ToDateTime(row["created_at"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToDateTime(row["dummy_expires_at"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToBoolean(row["is_expired"], System.Globalization.CultureInfo.InvariantCulture));
        }).ToArray();
    }

    public async Task<bool> RemoveDummyAccountAsync(string dummyId, CancellationToken cancellationToken)
    {
        // Dummy removal revokes sessions and checks references before deleting the account.
        var email = DummyAccountRules.EmailFromId(dummyId);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var rows = await QueryTransactionAsync(connection, transaction, """
            SELECT id FROM users WHERE email = @email AND is_dummy = TRUE LIMIT 1 FOR UPDATE
            """, cancellationToken, ("@email", email));
        if (rows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }
        var userId = Convert.ToInt64(rows[0]["id"], System.Globalization.CultureInfo.InvariantCulture);

        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM web_sessions WHERE JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Id')) = @user",
            cancellationToken, ("@user", userId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM account_audits WHERE actor_user_id = @user OR target_user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM session_audits WHERE actor_user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM platform_page_audits WHERE actor_user_id = @user",
            cancellationToken, ("@user", userId));
        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM user_reports WHERE reporter_user_id = @user OR reported_user_id = @user",
            cancellationToken, ("@user", userId));

        var remainingReferences = Convert.ToInt32(await ScalarTransactionAsync(
            connection,
            transaction,
            """
            SELECT
              (SELECT COUNT(*) FROM session_participants WHERE user_id = @user)
              + (SELECT COUNT(*) FROM study_sessions WHERE created_by_user_id = @user)
              + (SELECT COUNT(*) FROM conversations WHERE created_by_user_id = @user)
              + (SELECT COUNT(*) FROM conversation_members WHERE user_id = @user)
              + (SELECT COUNT(*) FROM messages WHERE sender_user_id = @user)
              + (SELECT COUNT(*) FROM research_consents WHERE user_id = @user)
              + (SELECT COUNT(*) FROM research_participants WHERE user_id = @user)
              + (SELECT COUNT(*)
                 FROM session_match_recommendations smr
                 JOIN match_recommendations mr ON mr.id = smr.match_recommendation_id
                 LEFT JOIN learning_requests lr ON lr.id = mr.learning_request_id
                 WHERE mr.tutor_user_id = @user OR lr.tutee_user_id = @user)
              + (SELECT COUNT(*) FROM chat_moderation_violations WHERE user_id = @user OR peer_user_id = @user)
              + (SELECT COUNT(*) FROM resource_audits WHERE reviewer_user_id = @user)
              + (SELECT COUNT(*) FROM session_feedback WHERE reviewer_user_id = @user)
              + (SELECT COUNT(*) FROM system_announcements WHERE author_user_id = @user)
              + (SELECT COUNT(*) FROM user_chat_mutes WHERE muted_by_user_id = @user)
            """,
            cancellationToken,
            ("@user", userId)), System.Globalization.CultureInfo.InvariantCulture);
        if (remainingReferences != 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new InvalidOperationException("Dummy account has linked test records. Remove its test sessions and moderation records before retrying.");
        }

        await ExecuteTransactionAsync(connection, transaction,
            "DELETE FROM users WHERE id = @user AND is_dummy = TRUE",
            cancellationToken, ("@user", userId));
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public Task<int> RecordTermsAcceptanceAsync(string email, string termsVersion, CancellationToken cancellationToken) =>
        ExecuteAsync(
            "UPDATE users SET terms_version = @version, terms_accepted_at = UTC_TIMESTAMP(3) WHERE LOWER(email) = LOWER(@email)",
            cancellationToken,
            ("@version", termsVersion),
            ("@email", email.Trim()));

    public Task<string> CreateSessionAsync(PalsUser user, CancellationToken cancellationToken) =>
        CreateSessionAsync(user, TimeSpan.FromHours(8), trustedAdminSession: false, cancellationToken);

    public Task<string> CreateTrustedAdminSessionAsync(
        PalsUser user,
        CancellationToken cancellationToken,
        DateTimeOffset? accessExpiresAt = null)
    {
        // Dummy accounts must never receive trusted privileged sessions.
        if (user.IsDummy || user.Role is not ("admin" or "developer"))
            throw new InvalidOperationException("Only a non-dummy privileged account can create a trusted admin session.");
        return CreateSessionAsync(
            user,
            TimeSpan.FromDays(5),
            trustedAdminSession: true,
            cancellationToken,
            accessExpiresAt);
    }

    private async Task<string> CreateSessionAsync(
        PalsUser user,
        TimeSpan lifetime,
        bool trustedAdminSession,
        CancellationToken cancellationToken,
        DateTimeOffset? accessExpiresAt = null)
    {
        if (lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromDays(5))
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        var now = DateTimeOffset.UtcNow;
        if (accessExpiresAt is { } accessExpiry && accessExpiry <= now)
            throw new InvalidOperationException("Temporary privileged access has expired.");

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace("+", "-", StringComparison.Ordinal).Replace("/", "_", StringComparison.Ordinal).TrimEnd('=');
        // Persist dummy identity and expiry with the shared session payload.
        var data = JsonSerializer.Serialize(new
        {
            user.Email,
            user.Role,
            user.Id,
            user.SchoolId,
            dummy = user.IsDummy,
            user.DummyExpiresAt,
            trustedAdminSession,
        });
        var expiresAt = now.Add(lifetime);
        if (accessExpiresAt is { } expiry && expiry < expiresAt)
            expiresAt = expiry;
        await ExecuteAsync(
            "INSERT INTO web_sessions (session_key, session_data, expires_at) VALUES (@key, @data, @expiresAt)",
            cancellationToken,
            ("@key", token),
            ("@data", data),
            ("@expiresAt", expiresAt.UtcDateTime));
        return token;
    }

    public async Task<string> CreateDummySessionAsync(PalsUser user, CancellationToken cancellationToken)
    {
        // Dummy sessions expire with the account and record the sign-in audit.
        if (!user.IsDummy || user.DummyExpiresAt is null)
            throw new InvalidOperationException("Only a live dummy account can create a dummy session.");
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
            .Replace("+", "-", StringComparison.Ordinal)
            .Replace("/", "_", StringComparison.Ordinal)
            .TrimEnd('=');
        var data = JsonSerializer.Serialize(new
        {
            user.Email,
            user.Role,
            user.Id,
            user.SchoolId,
            dummy = true,
            user.DummyExpiresAt,
        });

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO web_sessions (session_key, session_data, expires_at)
            SELECT @key, @data,
                   LEAST(DATE_ADD(UTC_TIMESTAMP(3), INTERVAL 8 HOUR), dummy_expires_at)
            FROM users
            WHERE id = @user AND is_dummy = TRUE AND account_status = 'active'
              AND dummy_expires_at > UTC_TIMESTAMP(3)
            """, cancellationToken,
            ("@key", token),
            ("@data", data),
            ("@user", user.Id));
        var sessionExists = Convert.ToInt32(await ScalarTransactionAsync(
            connection,
            transaction,
            "SELECT EXISTS(SELECT 1 FROM web_sessions WHERE session_key = @key)",
            cancellationToken,
            ("@key", token)), System.Globalization.CultureInfo.InvariantCulture);
        if (sessionExists == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new InvalidOperationException("Dummy account expired or became inactive before sign-in completed.");
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO account_audits (actor_user_id, target_user_id, audit_action, details)
            VALUES (@user, @user, 'dummy_sign_in', JSON_OBJECT('source', 'dummy_login'))
            """, cancellationToken, ("@user", user.Id));
        await transaction.CommitAsync(cancellationToken);
        return token;
    }

    public async Task<PalsUser?> FindSessionUserAsync(string token, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Id')) AS user_id,
                   JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Email')) AS email,
                   JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Role')) AS session_role,
                   JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.trustedAdminSession')) AS trusted_admin_session
            FROM web_sessions
            WHERE session_key = @key AND expires_at > UTC_TIMESTAMP(3)
            LIMIT 1
            """, cancellationToken, ("@key", token));
        var row = rows.SingleOrDefault();
        if (row is null) return null;
        var trustedAdminSession =
            bool.TryParse(Convert.ToString(row["trusted_admin_session"]), out var trusted)
            && trusted;
        if (long.TryParse(Convert.ToString(row["user_id"]), out var userId))
        {
            var user = await FindUserByIdAsync(userId, cancellationToken);
            if (user is null) return null;
            await TouchUserLastActivityAsync(user.Id, cancellationToken);
            return user with { TrustedAdminSession = trustedAdminSession };
        }
        var email = Convert.ToString(row["email"]);
        if (string.IsNullOrWhiteSpace(email)) return null;
        var account = await FindUserAsync(email, cancellationToken);
        if (account is null) return null;
        await TouchUserLastActivityAsync(account.Id, cancellationToken);
        return account with { TrustedAdminSession = trustedAdminSession };
    }

    public Task<int> RevokeSessionAsync(string token, CancellationToken cancellationToken) =>
        ExecuteAsync("DELETE FROM web_sessions WHERE session_key = @key", cancellationToken, ("@key", token));

    public async Task<List<Dictionary<string, object?>>> QueryAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 10;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < reader.FieldCount; index++) row[reader.GetName(index)] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            rows.Add(row);
        }
        return rows;
    }

    public async Task<DatabaseOverview> GetDatabaseOverviewAsync(CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var detailsCommand = connection.CreateCommand();
        detailsCommand.CommandText = """
            SELECT VERSION(),
                   (SELECT COUNT(*) FROM information_schema.TABLES
                    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE')
            """;
        detailsCommand.CommandTimeout = 10;
        string serverVersion;
        long tableCount;
        await using (var detailsReader = await detailsCommand.ExecuteReaderAsync(cancellationToken))
        {
            if (!await detailsReader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("The database did not return its overview.");
            serverVersion = Convert.ToString(detailsReader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "Unknown";
            tableCount = Convert.ToInt64(detailsReader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
        }

        await using var tablesCommand = connection.CreateCommand();
        tablesCommand.CommandText = """
            SELECT TABLE_NAME, TABLE_ROWS
            FROM information_schema.TABLES
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE'
            ORDER BY TABLE_NAME
            LIMIT 500
            """;
        tablesCommand.CommandTimeout = 10;
        var tableMetadata = new List<(string Name, long? EstimatedRows)>();
        await using (var tablesReader = await tablesCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await tablesReader.ReadAsync(cancellationToken))
            {
                var name = tablesReader.GetString(0);
                if (IsRestrictedDatabaseTable(name)) continue;
                long? estimatedRows = tablesReader.IsDBNull(1)
                    ? null
                    : Convert.ToInt64(tablesReader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                tableMetadata.Add((name, estimatedRows));
            }
        }

        tableMetadata = tableMetadata.Take(100).ToList();
        var columnsByTable = await ReadDatabaseColumnsAsync(connection, cancellationToken);
        var activityColumns = tableMetadata
            .Select(table => (table.Name, Column: SelectActivityColumn(columnsByTable.GetValueOrDefault(table.Name))))
            .Where(item => item.Column is not null)
            .ToArray();
        var activityByTable = await ReadDatabaseActivityAsync(connection, activityColumns, cancellationToken);
        var tables = tableMetadata.Select(table =>
        {
            var activityColumn = activityColumns.FirstOrDefault(item =>
                item.Name.Equals(table.Name, StringComparison.OrdinalIgnoreCase)).Column;
            return new DatabaseTableOverview(
                table.Name,
                table.EstimatedRows,
                activityColumn,
                activityColumn is null ? null : activityByTable.GetValueOrDefault(table.Name));
        }).ToArray();

        return new DatabaseOverview(serverVersion, tableCount, tables);
    }

    public async Task<DatabaseTablePage?> GetDatabaseTablePageAsync(string tableName, int page, CancellationToken cancellationToken)
    {
        if (page is < 1 or > DatabaseMaximumPage
            || string.IsNullOrWhiteSpace(tableName)
            || tableName.Length > 64
            || IsRestrictedDatabaseTable(tableName))
            return null;

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var columnsByTable = await ReadDatabaseColumnsAsync(connection, cancellationToken, tableName);
        if (!columnsByTable.TryGetValue(tableName, out var metadata)) return null;
        var canonicalTableName = columnsByTable.Keys.First(name =>
            name.Equals(tableName, StringComparison.OrdinalIgnoreCase));

        var columns = metadata.Where(IsBrowsableColumn).ToArray();
        if (columns.Length == 0) return null;
        var activityColumn = SelectActivityColumn(metadata);
        var quotedTable = QuoteDatabaseIdentifier(canonicalTableName);

        await using var countCommand = connection.CreateCommand();
        countCommand.CommandText = $"SELECT COUNT(*) FROM {quotedTable}";
        countCommand.CommandTimeout = 10;
        var totalRows = Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);

        var primaryKeyColumns = metadata
            .Where(column => column.ColumnKey.Equals("PRI", StringComparison.OrdinalIgnoreCase))
            .Select(column => QuoteDatabaseIdentifier(column.Name))
            .ToArray();
        if (primaryKeyColumns.Length == 0)
            primaryKeyColumns = [QuoteDatabaseIdentifier(columns[0].Name)];

        var projections = columns.Select(column =>
        {
            var identifier = QuoteDatabaseIdentifier(column.Name);
            return IsTextDatabaseType(column.DataType)
                ? $"LEFT({identifier}, {DatabaseMaximumCellLength + 1}) AS {identifier}"
                : identifier;
        });
        var offset = checked((page - 1) * DatabaseTablePageSize);
        await using var rowsCommand = connection.CreateCommand();
        rowsCommand.CommandText = $"""
            SELECT {string.Join(", ", projections)}
            FROM {quotedTable}
            ORDER BY {string.Join(", ", primaryKeyColumns)}
            LIMIT @limit OFFSET @offset
            """;
        rowsCommand.CommandTimeout = 10;
        rowsCommand.Parameters.AddWithValue("@limit", DatabaseTablePageSize);
        rowsCommand.Parameters.AddWithValue("@offset", offset);

        var rows = new List<Dictionary<string, object?>>();
        await using (var reader = await rowsCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var index = 0; index < reader.FieldCount; index++)
                {
                    var value = reader.IsDBNull(index) ? null : reader.GetValue(index);
                    if (value is string text && text.Length > DatabaseMaximumCellLength)
                        value = string.Concat(text.AsSpan(0, DatabaseMaximumCellLength), "…");
                    row[reader.GetName(index)] = value;
                }
                rows.Add(row);
            }
        }

        return new DatabaseTablePage(
            canonicalTableName,
            totalRows,
            page,
            DatabaseTablePageSize,
            activityColumn,
            columns.Select(column => new DatabaseTableColumn(
                column.Name,
                column.DataType,
                column.IsNullable)).ToArray(),
            rows);
    }

    public Task<List<Dictionary<string, object?>>> ListResourcesForDeveloperAsync(CancellationToken cancellationToken) =>
        QueryAsync("""
            SELECT r.id, r.owner_user_id, r.title, r.description, r.resource_type, r.resource_url,
                   r.visibility, r.status, r.moderation_status, r.original_file_name,
                   r.content_type, r.file_size_bytes, r.file_storage_key IS NOT NULL AS downloadable,
                   r.created_at, r.updated_at,
                   COALESCE(NULLIF(u.display_name, ''), 'PALs member') AS owner_name
            FROM resources r
            INNER JOIN users u ON u.id = r.owner_user_id
            ORDER BY r.created_at DESC, r.id DESC
            LIMIT 100
            """, cancellationToken);

    public async Task<long> CreateResourceAsync(
        long ownerUserId,
        string title,
        string? description,
        string resourceType,
        string? resourceUrl,
        string visibility,
        string status,
        string? fileStorageKey,
        string? originalFileName,
        string? contentType,
        long? fileSizeBytes,
        string auditNote,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO resources
                (owner_user_id, title, description, resource_type, resource_url, visibility, status,
                 moderation_status, file_storage_key, original_file_name, content_type, file_size_bytes)
            VALUES (@owner, @title, @description, @type, @url, @visibility, @status,
                    'pending', @storage_key, @file_name, @content_type, @file_size)
            """, cancellationToken,
            ("@owner", ownerUserId),
            ("@title", title),
            ("@description", description),
            ("@type", resourceType),
            ("@url", resourceUrl),
            ("@visibility", visibility),
            ("@status", status),
            ("@storage_key", fileStorageKey),
            ("@file_name", originalFileName),
            ("@content_type", contentType),
            ("@file_size", fileSizeBytes));
        var resourceId = Convert.ToInt64(await ScalarTransactionAsync(
            connection,
            transaction,
            "SELECT LAST_INSERT_ID()",
            cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes)
            VALUES (@resource, @reviewer, 'created', @notes)
            """, cancellationToken,
            ("@resource", resourceId),
            ("@reviewer", ownerUserId),
            ("@notes", auditNote));
        await transaction.CommitAsync(cancellationToken);
        return resourceId;
    }

    public async Task<ResourceRemovalResult> RemoveResourceAsync(
        long resourceId,
        long? ownerUserId,
        long actorUserId,
        string? confirmationName,
        string auditNote,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var rows = await QueryTransactionAsync(connection, transaction, """
            SELECT title, file_storage_key, moderation_status
            FROM resources
            WHERE id = @id AND (@owner IS NULL OR owner_user_id = @owner)
            FOR UPDATE
            """, cancellationToken,
            ("@id", resourceId),
            ("@owner", ownerUserId));
        if (rows.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ResourceRemovalStatus.NotFound, null);
        }

        if (string.Equals(Convert.ToString(rows[0]["moderation_status"]), "removed", StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ResourceRemovalStatus.NotFound, null);
        }

        var title = Convert.ToString(rows[0]["title"]) ?? "";
        if (!string.Equals(confirmationName?.Trim(), title, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ResourceRemovalStatus.ConfirmationMismatch, null);
        }

        var storageKey = Convert.ToString(rows[0]["file_storage_key"]);
        await ExecuteTransactionAsync(connection, transaction, """
            UPDATE resources
            SET moderation_status = 'removed', status = 'archived',
                file_storage_key = NULL, original_file_name = NULL, content_type = NULL, file_size_bytes = NULL
            WHERE id = @id
            """, cancellationToken, ("@id", resourceId));
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes)
            VALUES (@resource, @reviewer, 'removed', @notes)
            """, cancellationToken,
            ("@resource", resourceId),
            ("@reviewer", actorUserId),
            ("@notes", auditNote));
        await transaction.CommitAsync(cancellationToken);
        return new(ResourceRemovalStatus.Removed, storageKey);
    }

    private static async Task<Dictionary<string, List<DatabaseColumnMetadata>>> ReadDatabaseColumnsAsync(
        MySqlConnection connection,
        CancellationToken cancellationToken,
        string? onlyTable = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.TABLE_NAME, c.COLUMN_NAME, c.DATA_TYPE, c.COLUMN_KEY, c.IS_NULLABLE,
                   EXISTS (
                       SELECT 1
                       FROM information_schema.STATISTICS s
                       WHERE s.TABLE_SCHEMA = c.TABLE_SCHEMA
                         AND s.TABLE_NAME = c.TABLE_NAME
                         AND s.COLUMN_NAME = c.COLUMN_NAME
                         AND s.SEQ_IN_INDEX = 1
                   ) AS IS_LEADING_INDEXED
            FROM information_schema.COLUMNS c
            WHERE c.TABLE_SCHEMA = DATABASE()
            ORDER BY c.TABLE_NAME, c.ORDINAL_POSITION
            """;
        if (onlyTable is not null)
        {
            command.CommandText = """
                SELECT c.TABLE_NAME, c.COLUMN_NAME, c.DATA_TYPE, c.COLUMN_KEY, c.IS_NULLABLE,
                       EXISTS (
                           SELECT 1
                           FROM information_schema.STATISTICS s
                           WHERE s.TABLE_SCHEMA = c.TABLE_SCHEMA
                             AND s.TABLE_NAME = c.TABLE_NAME
                             AND s.COLUMN_NAME = c.COLUMN_NAME
                             AND s.SEQ_IN_INDEX = 1
                       ) AS IS_LEADING_INDEXED
                FROM information_schema.COLUMNS c
                WHERE c.TABLE_SCHEMA = DATABASE() AND c.TABLE_NAME = @table
                ORDER BY c.ORDINAL_POSITION
                """;
            command.Parameters.AddWithValue("@table", onlyTable);
        }
        command.CommandTimeout = 10;

        var result = new Dictionary<string, List<DatabaseColumnMetadata>>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var tableName = reader.GetString(0);
            if (!result.TryGetValue(tableName, out var columns))
            {
                columns = [];
                result.Add(tableName, columns);
            }
            columns.Add(new DatabaseColumnMetadata(
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4).Equals("YES", StringComparison.OrdinalIgnoreCase),
                Convert.ToBoolean(reader.GetValue(5), System.Globalization.CultureInfo.InvariantCulture)));
        }
        return result;
    }

    private static string? SelectActivityColumn(IReadOnlyList<DatabaseColumnMetadata>? columns)
    {
        if (columns is null) return null;
        foreach (var preferredName in ActivityColumnPriority)
        {
            var column = columns.FirstOrDefault(item =>
                item.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase)
                && item.IsLeadingIndexed
                && IsDateDatabaseType(item.DataType));
            if (column is not null) return column.Name;
        }
        return null;
    }

    private static async Task<Dictionary<string, IReadOnlyList<long>>> ReadDatabaseActivityAsync(
        MySqlConnection connection,
        IReadOnlyList<(string Name, string? Column)> activityColumns,
        CancellationToken cancellationToken)
    {
        var startDate = DateTime.UtcNow.Date.AddDays(-(DatabaseActivityWindowDays - 1));
        var endDate = DateTime.UtcNow.Date.AddDays(1);
        var activity = activityColumns.ToDictionary(
            item => item.Name,
            _ => (IReadOnlyList<long>)new long[DatabaseActivityWindowDays],
            StringComparer.OrdinalIgnoreCase);
        if (activityColumns.Count == 0) return activity;

        var queryParts = new List<string>(activityColumns.Count);
        await using var command = connection.CreateCommand();
        for (var index = 0; index < activityColumns.Count; index++)
        {
            var item = activityColumns[index];
            var tableIdentifier = QuoteDatabaseIdentifier(item.Name);
            var columnIdentifier = QuoteDatabaseIdentifier(item.Column!);
            queryParts.Add($"""
                SELECT @table_{index} AS table_name, DATE({columnIdentifier}) AS activity_date, COUNT(*) AS activity_count
                FROM {tableIdentifier}
                WHERE {columnIdentifier} >= @activity_start AND {columnIdentifier} < @activity_end
                GROUP BY DATE({columnIdentifier})
                """);
            command.Parameters.AddWithValue($"@table_{index}", item.Name);
        }
        command.CommandText = string.Join(" UNION ALL ", queryParts);
        command.CommandTimeout = 10;
        command.Parameters.AddWithValue("@activity_start", startDate);
        command.Parameters.AddWithValue("@activity_end", endDate);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var tableName = reader.GetString(0);
            var activityDate = Convert.ToDateTime(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture).Date;
            var index = (activityDate - startDate).Days;
            if (index is < 0 or >= DatabaseActivityWindowDays
                || !activity.TryGetValue(tableName, out var counts))
                continue;
            var mutableCounts = (long[])counts;
            mutableCounts[index] = Convert.ToInt64(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
        }
        return activity;
    }

    private static bool IsRestrictedDatabaseTable(string name) =>
        RestrictedDatabaseTables.Contains(name)
        || name.StartsWith("identity_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("credential", StringComparison.OrdinalIgnoreCase)
        || name.Contains("password", StringComparison.OrdinalIgnoreCase)
        || name.Contains("secret", StringComparison.OrdinalIgnoreCase)
        || name.Contains("token", StringComparison.OrdinalIgnoreCase)
        || name.Contains("verification", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("auth_", StringComparison.OrdinalIgnoreCase)
        || name.Contains("mfa", StringComparison.OrdinalIgnoreCase);

    private static bool IsBrowsableColumn(DatabaseColumnMetadata column)
    {
        var name = column.Name;
        return !name.Contains("password", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("hash", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("secret", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("token", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("credential", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("authenticator", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("session_key", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("session_data", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("participant_key", StringComparison.OrdinalIgnoreCase)
            && !name.Contains("recovery_code", StringComparison.OrdinalIgnoreCase)
            && !IsRestrictedDatabaseType(column.DataType);
    }

    private static bool IsRestrictedDatabaseType(string dataType) =>
        dataType.Equals("json", StringComparison.OrdinalIgnoreCase)
        || dataType.Equals("geometry", StringComparison.OrdinalIgnoreCase)
        || dataType.Equals("binary", StringComparison.OrdinalIgnoreCase)
        || dataType.Equals("varbinary", StringComparison.OrdinalIgnoreCase)
        || dataType.EndsWith("blob", StringComparison.OrdinalIgnoreCase);

    private static bool IsTextDatabaseType(string dataType) =>
        dataType.Equals("char", StringComparison.OrdinalIgnoreCase)
        || dataType.Equals("varchar", StringComparison.OrdinalIgnoreCase)
        || dataType.EndsWith("text", StringComparison.OrdinalIgnoreCase);

    private static bool IsDateDatabaseType(string dataType) =>
        dataType.Equals("date", StringComparison.OrdinalIgnoreCase)
        || dataType.Equals("datetime", StringComparison.OrdinalIgnoreCase)
        || dataType.Equals("timestamp", StringComparison.OrdinalIgnoreCase);

    private static string QuoteDatabaseIdentifier(string identifier) =>
        $"`{identifier.Replace("`", "``", StringComparison.Ordinal)}`";

    private sealed record DatabaseColumnMetadata(
        string Name,
        string DataType,
        string ColumnKey,
        bool IsNullable,
        bool IsLeadingIndexed);

    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static ChatMessage ToChatMessage(Dictionary<string, object?> row) =>
        new(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            row["client_message_id"] is null ? null : Convert.ToString(row["client_message_id"]),
            Convert.ToInt64(row["conversation_id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt64(row["sender_user_id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["sender_name"]) ?? "",
            Convert.ToString(row["message_body"]) ?? "",
            UtcDateTime(row["sent_at"]))
        {
            SenderRole = Convert.ToString(row.GetValueOrDefault("sender_role")) ?? "student",
        };

    private static DateTime UtcDateTime(object? value) =>
        DateTime.SpecifyKind(
            Convert.ToDateTime(value, System.Globalization.CultureInfo.InvariantCulture),
            DateTimeKind.Utc);

    private static DateTimeOffset ToUtcDateTimeOffset(object? value)
    {
        if (value is DateTimeOffset offset) return offset.ToUniversalTime();
        if (value is DateTime dateTime)
            return new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc));
        throw new InvalidOperationException("The database returned an invalid UTC timestamp.");
    }

    private static DateTimeOffset? ToNullableUtcDateTimeOffset(object? value) =>
        value is null ? null : ToUtcDateTimeOffset(value);

    private static Task<int> AddUserNotificationTransactionAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        long recipientUserId,
        long? actorUserId,
        string eventType,
        string entityType,
        long entityId,
        string title,
        string summary,
        CancellationToken cancellationToken) =>
        ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO user_notifications
                (recipient_user_id, actor_user_id, event_type, entity_type, entity_id, title, summary)
            VALUES (@recipient, @actor, @event, @entity_type, @entity, @title, @summary)
            """, cancellationToken,
            ("@recipient", recipientUserId),
            ("@actor", actorUserId),
            ("@event", eventType),
            ("@entity_type", entityType),
            ("@entity", entityId),
            ("@title", LimitNotificationText(title, 120)),
            ("@summary", LimitNotificationText(summary, 240)));

    private static Task<int> AddAdminNotificationsTransactionAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        long? actorUserId,
        string eventType,
        string entityType,
        long entityId,
        string title,
        string summary,
        CancellationToken cancellationToken) =>
        ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO user_notifications
                (recipient_user_id, actor_user_id, event_type, entity_type, entity_id, title, summary)
            SELECT DISTINCT recipient.user_id, @actor, @event, @entity_type, @entity, @title, @summary
            FROM user_roles recipient
            JOIN roles role ON role.id = recipient.role_id
            WHERE role.role_key IN ('admin', 'developer')
              AND (@actor IS NULL OR recipient.user_id <> @actor)
            """, cancellationToken,
            ("@actor", actorUserId),
            ("@event", eventType),
            ("@entity_type", entityType),
            ("@entity", entityId),
            ("@title", LimitNotificationText(title, 120)),
            ("@summary", LimitNotificationText(summary, 240)));

    private static string LimitNotificationText(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];

    private static async Task<List<Dictionary<string, object?>>> QueryTransactionAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < reader.FieldCount; index++)
                row[reader.GetName(index)] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            rows.Add(row);
        }
        return rows;
    }

    public async Task<object?> ScalarAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task<int> ExecuteTransactionAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<object?> ScalarTransactionAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static void AddParameters(MySqlCommand command, IEnumerable<(string Name, object? Value)> parameters)
    {
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
    }

    private static Dictionary<string, object?> SafePage(Dictionary<string, object?> row)
    {
        var rolesText = Convert.ToString(row["allowed_roles"]);
        string[] roles;
        try
        {
            roles = string.IsNullOrWhiteSpace(rolesText)
                ? []
                : JsonSerializer.Deserialize<string[]>(rolesText) ?? [];
        }
        catch (JsonException)
        {
            roles = [];
        }

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = Convert.ToInt64(row["id"]),
            ["pageKey"] = Convert.ToString(row["page_key"]),
            ["title"] = Convert.ToString(row["title"]),
            ["route"] = Convert.ToString(row["route"]),
            ["isEnabled"] = Convert.ToBoolean(row["is_enabled"]),
            ["showInNavigation"] = Convert.ToBoolean(row["show_in_navigation"]),
            ["allowedRoles"] = roles,
        };
    }

    private static string DisplayName(string email)
    {
        return DummyAccountRules.DisplayNameFromEmail(email);
    }

    // Restore dummy identity and expiry when materializing an account row.
    private static PalsUser ToPalsUser(IReadOnlyDictionary<string, object?> row) =>
        new(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["email"])!,
            Convert.ToString(row["display_name"])!,
            Convert.ToString(row["role_key"])!,
            Convert.ToString(row["account_status"])!,
            row.GetValueOrDefault("school_id") is DBNull
                ? null
                : Convert.ToString(row.GetValueOrDefault("school_id")),
            row.GetValueOrDefault("is_dummy") is not null
                && Convert.ToBoolean(row.GetValueOrDefault("is_dummy"), System.Globalization.CultureInfo.InvariantCulture),
            row.GetValueOrDefault("dummy_expires_at") is null or DBNull
                ? null
                : Convert.ToDateTime(row.GetValueOrDefault("dummy_expires_at"), System.Globalization.CultureInfo.InvariantCulture));
}

public sealed class ProfileRequirementsException : InvalidOperationException
{
    public ProfileRequirementsException(string message) : base(message) { }
}

public sealed class ConnectionRequestConflictException : InvalidOperationException
{
    public ConnectionRequestConflictException(string message) : base(message) { }
}
