using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Palsys.Server.Data;
using Palsys.Server.Identity;

namespace Palsys.Server;

public static class ServerCli
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, CancellationToken cancellationToken = default)
    {
        if (args.Length == 1 && args[0] == "register-list")
        {
            var identityStore = services.GetRequiredService<DeveloperIdentityStore>();
            var accounts = (await identityStore.ListPrivilegedAccountsAsync())
                .Select(account => new
                {
                    email = account.Email,
                    account.Roles,
                    passwordAssigned = account.HasPassword,
                })
                .ToArray();
            WriteJson(accounts);
            return 0;
        }

        if (args.Length == 1 && args[0] == "userctrl-list")
        {
            var store = services.GetRequiredService<PalsDataStore>();
            var accounts = (await store.ListAccountSummariesAsync(cancellationToken))
                .Where(IsStudentAccount)
                .Select(account => new
                {
                    account.Id,
                    account.Email,
                    displayName = account.DisplayName,
                    accountStatus = account.Status,
                    account.Roles,
                })
                .ToArray();
            WriteJson(accounts);
            return 0;
        }

        if (args.Length == 2 && args[0] == "userctrl-read"
            && long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            && userId > 0)
        {
            return await ReadUserAsync(userId, services.GetRequiredService<PalsDataStore>(), cancellationToken);
        }

        Console.Error.WriteLine("""
            Usage:
              --cli register-list
              --cli userctrl-list
              --cli userctrl-read USERID
            """);
        return 2;
    }

    private static async Task<int> ReadUserAsync(long userId, PalsDataStore store, CancellationToken cancellationToken)
    {
        var account = await store.FindAccountSummaryAsync(userId, cancellationToken);
        if (account is null || !IsStudentAccount(account))
        {
            Console.Error.WriteLine($"Student account {userId} was not found.");
            return 1;
        }

        var profile = await store.GetProfileAsync(userId, cancellationToken);
        var userParameter = userId.ToString(CultureInfo.InvariantCulture);
        var loginSessions = await store.QueryAsync("""
            SELECT created_at, expires_at, (expires_at > UTC_TIMESTAMP(3)) AS is_active
            FROM web_sessions
            WHERE JSON_UNQUOTE(JSON_EXTRACT(session_data, '$.Id')) = @user_id
            ORDER BY created_at DESC
            LIMIT 10
            """, cancellationToken, ("@user_id", userParameter));
        var learningSessions = await store.QueryAsync("""
            SELECT ss.id, ss.session_type, subjects.name AS subject,
                   ss.scheduled_start_utc, ss.scheduled_end_utc,
                   ss.session_status, mine.participation_status
            FROM session_participants mine
            JOIN study_sessions ss ON ss.id = mine.study_session_id
            LEFT JOIN subjects ON subjects.id = ss.subject_id
            WHERE mine.user_id = @user_id
            ORDER BY ss.scheduled_start_utc DESC, ss.id DESC
            LIMIT 10
            """, cancellationToken, ("@user_id", userId));
        var accountAudits = await store.QueryAsync("""
            SELECT audit_action, created_at
            FROM account_audits
            WHERE target_user_id = @user_id OR actor_user_id = @user_id
            ORDER BY created_at DESC
            LIMIT 10
            """, cancellationToken, ("@user_id", userId));
        var sessionAudits = await store.QueryAsync("""
            SELECT sa.session_id, sa.previous_status, sa.next_status, sa.created_at
            FROM session_audits sa
            WHERE sa.actor_user_id = @user_id
               OR EXISTS (
                   SELECT 1 FROM session_participants sp
                   WHERE sp.study_session_id = sa.session_id AND sp.user_id = @user_id
               )
            ORDER BY sa.created_at DESC
            LIMIT 10
            """, cancellationToken, ("@user_id", userId));

        var activity = new List<(DateTime Timestamp, object Event)>();
        activity.AddRange(accountAudits.Select(row =>
        {
            var timestamp = Convert.ToDateTime(row["created_at"], CultureInfo.InvariantCulture);
            return (timestamp, (object)new
            {
                timestamp,
                category = "account",
                action = Convert.ToString(row["audit_action"]),
            });
        }));
        activity.AddRange(sessionAudits.Select(row =>
        {
            var timestamp = Convert.ToDateTime(row["created_at"], CultureInfo.InvariantCulture);
            return (timestamp, (object)new
            {
                timestamp,
                category = "learning-session",
                sessionId = Convert.ToInt64(row["session_id"], CultureInfo.InvariantCulture),
                previousStatus = Convert.ToString(row["previous_status"]),
                nextStatus = Convert.ToString(row["next_status"]),
            });
        }));

        WriteJson(new
        {
            user = new
            {
                account.Id,
                account.Email,
                displayName = account.DisplayName,
                accountStatus = account.Status,
                account.Roles,
                grade = profile?.GetValueOrDefault("grade"),
                section = profile?.GetValueOrDefault("section"),
            },
            loginSessions = loginSessions.Select(row => new
            {
                createdAt = row["created_at"],
                expiresAt = row["expires_at"],
                isActive = Convert.ToBoolean(row["is_active"], CultureInfo.InvariantCulture),
            }),
            loginSessionHistoryNote = "Only retained web_sessions rows are shown. Revoked sessions are deleted, so this is not a complete login history.",
            lastSeen = (string?)null,
            lastSeenNote = "Last-seen time is not tracked by the current server.",
            lastDevice = (string?)null,
            lastDeviceNote = "Device or user-agent information is not tracked by the current server.",
            learningSessions = learningSessions.Select(row => new
            {
                id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture),
                sessionType = Convert.ToString(row["session_type"]),
                subject = Convert.ToString(row["subject"]),
                scheduledStartUtc = row["scheduled_start_utc"],
                scheduledEndUtc = row["scheduled_end_utc"],
                status = Convert.ToString(row["session_status"]),
                participationStatus = Convert.ToString(row["participation_status"]),
            }),
            recordedActivity = activity
                .OrderByDescending(entry => entry.Timestamp)
                .Take(20)
                .Select(entry => entry.Event),
            recordedActivityNote = "Only account and learning-session audit events are included; this is not a complete activity history.",
        });
        return 0;
    }

    private static bool IsStudentAccount(PalsAccountSummary account) =>
        !account.Roles.Any(role => role is "admin" or "developer");

    private static void WriteJson<T>(T value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));
}
