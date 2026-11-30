using MySqlConnector;
using System.Security.Cryptography;
using System.Text.Json;

namespace Palsys.Server.Data;

public sealed record PalsUser(long Id, string Email, string DisplayName, string Role, string Status);
public sealed record PalsAccountSummary(long Id, string Email, string DisplayName, string Status, IReadOnlyList<string> Roles);

public enum SessionStatusUpdateResult
{
    Updated,
    NotFound,
    InvalidTransition,
    InviteeResponseRequired,
}

public sealed class PalsDataStore
{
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
            WHERE LOWER(u.email) = LOWER(@email) AND u.account_status = 'active'
            ORDER BY u.id ASC
            LIMIT 1
            """;
        var rows = await QueryAsync(sql, cancellationToken, ("@email", email.Trim()));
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
            INSERT INTO session_match_recommendations (study_session_id, match_recommendation_id)
            VALUES (@session, @recommendation)
            """, cancellationToken,
            ("@session", sessionId), ("@recommendation", recommendationId));

        await transaction.CommitAsync(cancellationToken);
        return sessionId;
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

    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken);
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
