using MySqlConnector;
using System.Security.Cryptography;
using System.Text.Json;

namespace Palsys.Server.Data;

public sealed record PalsUser(long Id, string Email, string DisplayName, string Role, string Status);
public sealed record PalsAccountSummary(long Id, string Email, string DisplayName, string Status, IReadOnlyList<string> Roles);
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
    DateTime ScheduledStartUtc,
    string? PeerName,
    string? PeerRole,
    long? LastMessageId,
    string? LastMessage,
    DateTime? LastMessageSentAt);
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
public sealed record ChatMessageReaction(string Reaction, int Count, bool ReactedByMe);
public enum ResourceRemovalStatus { Removed, NotFound, ConfirmationMismatch }
public sealed record ResourceRemovalResult(ResourceRemovalStatus Status, string? StorageKey);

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
}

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
        const string sql = """
            SELECT u.id, u.email, u.display_name, u.account_status,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS role_key
            FROM users u
            WHERE u.email = @email AND u.account_status = 'active'
            ORDER BY u.id ASC
            LIMIT 1
            """;
        var rows = await QueryAsync(sql, cancellationToken, ("@email", email.Trim().ToLowerInvariant()));
        if (rows.Count == 0) return null;
        var row = rows[0];
        return new PalsUser(Convert.ToInt64(row["id"]), Convert.ToString(row["email"])!, Convert.ToString(row["display_name"])!, Convert.ToString(row["role_key"])!, Convert.ToString(row["account_status"])!);
    }

    public async Task<PalsUser?> FindUserByIdAsync(long userId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS role_key
            FROM users u
            WHERE u.id = @id AND u.account_status = 'active'
            LIMIT 1
            """, cancellationToken, ("@id", userId));
        if (rows.Count == 0) return null;
        var row = rows[0];
        return new PalsUser(Convert.ToInt64(row["id"]), Convert.ToString(row["email"])!, Convert.ToString(row["display_name"])!, Convert.ToString(row["role_key"])!, Convert.ToString(row["account_status"])!);
    }

    public async Task<Dictionary<string, object?>?> GetProfileAsync(long userId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status,
                   sp.grade_level, COALESCE(sp.section, sp.strand) AS section, sp.bio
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
            WHERE ur.user_id = @user
            ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student')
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
            ["account_status"] = Convert.ToString(row["account_status"]),
            ["grade"] = row["grade_level"] is null ? null : $"Grade {Convert.ToInt32(row["grade_level"])}",
            ["section"] = Convert.ToString(row["section"]),
            ["bio"] = Convert.ToString(row["bio"]),
            ["role"] = roleNames.FirstOrDefault() ?? "student",
            ["roles"] = roleNames,
            ["subjects"] = subjectNames,
        };
    }

    public async Task<PalsAccountSummary?> FindAccountSummaryAsync(long userId, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status,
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
            roles);
    }

    public async Task<IReadOnlyList<PalsAccountSummary>> ListAccountSummariesAsync(CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT u.id, u.email, u.display_name, u.account_status,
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
                roles);
        }).ToArray();
    }

    public async Task UpdateProfileAsync(
        long userId,
        string? displayName,
        int? grade,
        string? section,
        string? bio,
        IReadOnlyCollection<string>? roles,
        IReadOnlyCollection<string>? subjects,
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
            if (grade is null || string.IsNullOrWhiteSpace(section))
                throw new ProfileRequirementsException("Grade and section are required when creating a profile.");
            await ExecuteTransactionAsync(connection, transaction, """
                INSERT INTO student_profiles (user_id, grade_level, strand, bio, section)
                VALUES (@user, @grade, @section, @bio, @section)
                """, cancellationToken,
                ("@user", userId), ("@grade", grade), ("@section", section.Trim()), ("@bio", bio));
        }
        else
        {
            await ExecuteTransactionAsync(connection, transaction, """
                UPDATE student_profiles
                SET grade_level = COALESCE(@grade, grade_level),
                    strand = COALESCE(@section, strand),
                    section = COALESCE(@section, section),
                    bio = COALESCE(@bio, bio),
                    updated_at = CURRENT_TIMESTAMP(3)
                WHERE user_id = @user
                """, cancellationToken,
                ("@user", userId), ("@grade", grade), ("@section", string.IsNullOrWhiteSpace(section) ? null : section.Trim()), ("@bio", bio));
        }

        if (roles is not null)
        {
            await ExecuteTransactionAsync(connection, transaction, """
                DELETE ur FROM user_roles ur
                JOIN roles r ON r.id = ur.role_id
                WHERE ur.user_id = @user AND r.role_key IN ('tutor', 'tutee')
                """, cancellationToken, ("@user", userId));
            foreach (var role in roles)
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    INSERT INTO roles (role_key, description) VALUES (@role, @description)
                    ON DUPLICATE KEY UPDATE description = VALUES(description)
                    """, cancellationToken, ("@role", role), ("@description", $"{role} PALs participant"));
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

        var requestSubjectId = await ScalarTransactionAsync(connection, transaction, """
            SELECT subject_id
            FROM learning_requests
            WHERE id = @request AND tutee_user_id = @tutee AND request_status = 'open'
            FOR UPDATE
            """, cancellationToken,
            ("@request", learningRequestId), ("@tutee", tuteeUserId));
        if (requestSubjectId is null
            || Convert.ToInt64(requestSubjectId, System.Globalization.CultureInfo.InvariantCulture) != subjectId)
            throw new ConnectionRequestConflictException("The learning request is no longer open for this match.");

        var eligibleTutor = await ScalarTransactionAsync(connection, transaction, """
            SELECT COUNT(*)
            FROM users u
            JOIN user_roles ur ON ur.user_id = u.id
            JOIN roles r ON r.id = ur.role_id AND r.role_key = 'tutor'
            JOIN tutor_subjects ts ON ts.tutor_user_id = u.id AND ts.subject_id = @subject
            WHERE u.id = @tutor AND u.account_status = 'active'
              AND ts.verification_status = 'verified'
            """, cancellationToken,
            ("@subject", subjectId), ("@tutor", tutorUserId));
        if (Convert.ToInt32(eligibleTutor, System.Globalization.CultureInfo.InvariantCulture) == 0)
            throw new ConnectionRequestConflictException("The tutor is no longer active for this subject.");

        var pendingSession = await ScalarTransactionAsync(connection, transaction, """
            SELECT ss.id
            FROM match_recommendations mr
            JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
            JOIN study_sessions ss ON ss.id = smr.study_session_id
            WHERE mr.learning_request_id = @request
              AND mr.tutor_user_id = @tutor
              AND ss.session_status IN ('requested', 'confirmed')
            LIMIT 1
            FOR UPDATE
            """, cancellationToken,
            ("@request", learningRequestId), ("@tutor", tutorUserId));
        if (pendingSession is not null)
            throw new ConnectionRequestConflictException("A session request for this match is already active.");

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
                    recommendation_status)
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

        await transaction.CommitAsync(cancellationToken);
        return sessionId;
    }

    public async Task<IReadOnlyList<ChatConversation>> ListChatConversationsAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT c.id, s.name AS subject, ss.session_status, ss.scheduled_start_utc,
                   MAX(CASE WHEN peer_member.user_id <> @user THEN peer_user.display_name END) AS peer_name,
                   MAX(CASE WHEN peer_member.user_id <> @user THEN peer.participant_role END) AS peer_role,
                   latest.id AS last_message_id, latest.message_body AS last_message,
                   latest.sent_at AS last_message_sent_at
            FROM conversations c
            JOIN study_sessions ss ON ss.id = c.study_session_id
            JOIN subjects s ON s.id = ss.subject_id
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
                  ORDER BY m.id DESC
                  LIMIT 1
              )
            WHERE c.archived_at IS NULL
            GROUP BY c.id, s.name, ss.session_status, ss.scheduled_start_utc,
                     ss.created_at, latest.id, latest.message_body, latest.sent_at
            ORDER BY COALESCE(latest.sent_at, ss.created_at) DESC, c.id DESC
            """, cancellationToken, ("@user", userId));

        return rows.Select(row => new ChatConversation(
            Convert.ToInt64(row["id"], System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToString(row["subject"]) ?? "",
            Convert.ToString(row["session_status"]) ?? "",
            UtcDateTime(row["scheduled_start_utc"]),
            row["peer_name"] is null ? null : Convert.ToString(row["peer_name"]),
            row["peer_role"] is null ? null : Convert.ToString(row["peer_role"]),
            row["last_message_id"] is null ? null : Convert.ToInt64(row["last_message_id"], System.Globalization.CultureInfo.InvariantCulture),
            row["last_message"] is null ? null : Convert.ToString(row["last_message"]),
            row["last_message_sent_at"] is null ? null : UtcDateTime(row["last_message_sent_at"])))
            .ToArray();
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
        var rows = await QueryAsync("""
            SELECT m.id, m.client_message_id, m.conversation_id, m.sender_user_id,
                   u.display_name AS sender_name,
                   COALESCE((SELECT r.role_key FROM user_roles ur JOIN roles r ON r.id = ur.role_id
                             WHERE ur.user_id = u.id ORDER BY FIELD(r.role_key, 'admin', 'developer', 'tutor', 'tutee', 'student') LIMIT 1), 'student')
                   AS sender_role,
                   m.message_body, m.sent_at
            FROM messages m
            JOIN users u ON u.id = m.sender_user_id
            WHERE m.conversation_id = @conversation
              AND m.moderation_status = 'visible'
              AND (@before IS NULL OR m.id < @before)
            ORDER BY m.id DESC
            LIMIT @limit
            """, cancellationToken,
            ("@conversation", conversationId), ("@before", beforeMessageId), ("@limit", limit));
        var messages = rows.Select(ToChatMessage).Reverse().ToArray();
        if (messages.Length == 0) return messages;

        var parameters = messages.Select((message, index) =>
                (Name: $"@message_{index}", Value: (object?)message.Id))
            .Append(("@current_user", (object?)viewerUserId))
            .ToArray();
        var placeholders = string.Join(", ", messages.Select((_, index) => $"@message_{index}"));
        var reactionRows = await QueryAsync($"""
            SELECT message_id, reaction, COUNT(*) AS reaction_count,
                   MAX(CASE WHEN user_id = @current_user THEN 1 ELSE 0 END) AS reacted_by_me
            FROM chat_message_reactions
            WHERE message_id IN ({placeholders})
            GROUP BY message_id, reaction
            """, cancellationToken, parameters);
        var reactionsByMessage = reactionRows
            .GroupBy(row => Convert.ToInt64(row["message_id"], System.Globalization.CultureInfo.InvariantCulture))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ChatMessageReaction>)group.Select(row => new ChatMessageReaction(
                    Convert.ToString(row["reaction"]) ?? "",
                    Convert.ToInt32(row["reaction_count"], System.Globalization.CultureInfo.InvariantCulture),
                    Convert.ToInt32(row["reacted_by_me"], System.Globalization.CultureInfo.InvariantCulture) != 0))
                    .ToArray());
        return messages.Select(message => message with
        {
            Reactions = reactionsByMessage.GetValueOrDefault(message.Id, []),
        }).ToArray();
    }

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
            SELECT ss.session_status
            FROM conversations c
            JOIN study_sessions ss ON ss.id = c.study_session_id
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

        var sessionStatus = Convert.ToString(accessRows[0]["session_status"]) ?? "";
        if (sessionStatus is "cancelled" or "no_show")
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

        string previousStatus;
        long creatorUserId;
        string participantStatus;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ss.session_status, ss.created_by_user_id, mine.participation_status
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
                WHERE smr.study_session_id = @session AND lr.request_status = 'open'
                """, cancellationToken, ("@session", sessionId));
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
            if (previousStatus == "confirmed")
            {
                await ExecuteTransactionAsync(connection, transaction, """
                    UPDATE learning_requests lr
                    JOIN match_recommendations mr ON mr.learning_request_id = lr.id
                    JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                    SET lr.request_status = 'open'
                    WHERE smr.study_session_id = @session AND lr.request_status = 'matched'
                    """, cancellationToken, ("@session", sessionId));
            }
        }

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO session_audits (actor_user_id, session_id, previous_status, next_status)
            VALUES (@actor, @session, @previous, @next)
            """, cancellationToken,
            ("@actor", actorUserId), ("@session", sessionId), ("@previous", previousStatus), ("@next", nextStatus));
        await transaction.CommitAsync(cancellationToken);
        return SessionStatusUpdateResult.Updated;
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
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO roles (role_key, description) VALUES ('student', 'Student using PALs')
            ON DUPLICATE KEY UPDATE description = VALUES(description)
            """, cancellationToken);
        await ExecuteTransactionAsync(connection, transaction, """
            INSERT INTO users (external_subject, email, display_name, account_status, terms_version, terms_accepted_at)
            VALUES (@subject, @email, @display_name, 'active', NULL, NULL)
            ON DUPLICATE KEY UPDATE
              id = LAST_INSERT_ID(id),
              terms_accepted_at = IF(terms_version = 'development', NULL, terms_accepted_at),
              terms_version = IF(terms_version = 'development', NULL, terms_version),
              account_status = 'active',
              updated_at = CURRENT_TIMESTAMP(3)
            """, cancellationToken,
            ("@subject", $"local:{normalizedEmail}"),
            ("@email", normalizedEmail),
            ("@display_name", DisplayName(email)));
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

    public Task<int> RecordTermsAcceptanceAsync(string email, string termsVersion, CancellationToken cancellationToken) =>
        ExecuteAsync(
            "UPDATE users SET terms_version = @version, terms_accepted_at = UTC_TIMESTAMP(3) WHERE LOWER(email) = LOWER(@email)",
            cancellationToken,
            ("@version", termsVersion),
            ("@email", email.Trim()));

    public async Task<string> CreateSessionAsync(PalsUser user, CancellationToken cancellationToken)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace("+", "-", StringComparison.Ordinal).Replace("/", "_", StringComparison.Ordinal).TrimEnd('=');
        var data = JsonSerializer.Serialize(new { user.Email, user.Role, user.Id });
        await ExecuteAsync("INSERT INTO web_sessions (session_key, session_data, expires_at) VALUES (@key, @data, DATE_ADD(UTC_TIMESTAMP(3), INTERVAL 8 HOUR))", cancellationToken, ("@key", token), ("@data", data));
        return token;
    }

    public async Task<PalsUser?> FindSessionUserAsync(string token, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("""
            SELECT JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Id')) AS user_id,
                   JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Email')) AS email
            FROM web_sessions
            WHERE session_key = @key AND expires_at > UTC_TIMESTAMP(3)
            LIMIT 1
            """, cancellationToken, ("@key", token));
        var row = rows.SingleOrDefault();
        if (row is null) return null;
        if (long.TryParse(Convert.ToString(row["user_id"]), out var userId))
            return await FindUserByIdAsync(userId, cancellationToken);
        var email = Convert.ToString(row["email"]);
        return string.IsNullOrWhiteSpace(email) ? null : await FindUserAsync(email, cancellationToken);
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
        var local = email[..email.IndexOf('@')];
        return string.Join(' ', local.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    }
}

public sealed class ProfileRequirementsException : InvalidOperationException
{
    public ProfileRequirementsException(string message) : base(message) { }
}

public sealed class ConnectionRequestConflictException : InvalidOperationException
{
    public ConnectionRequestConflictException(string message) : base(message) { }
}
