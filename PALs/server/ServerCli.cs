using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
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

        if (args.Length > 0 && args[0] == "dummy")
        {
            var dummyAccountEnabled = services.GetRequiredService<IConfiguration>()
                .GetValue("DUMMY_ACCOUNT", true);
            if (!dummyAccountEnabled && args.Length > 1 && args[1] == "create")
            {
                Console.Error.WriteLine("Dummy-account creation is disabled by DUMMY_ACCOUNT.");
                return 2;
            }
            return await RunDummyAsync(args[1..], services.GetRequiredService<PalsDataStore>(), cancellationToken);
        }

        if (args.Length > 0 && args[0] == "assign")
            return await RunAssignAsync(args[1..], services.GetRequiredService<IConfiguration>(), cancellationToken);

        if (args.Length == 1 && args[0] == "userctrl-list")
        {
            var store = services.GetRequiredService<PalsDataStore>();
            var accounts = (await store.ListAccountSummariesAsync(cancellationToken))
                .Where(account => IsStudentAccount(account) && !account.IsDummy)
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
              --cli assign developer EMAIL
              --cli dummy create -ID 123456 [-n NAME] [-r ROLE ...]
              --cli dummy list
              --cli dummy remove -ID 123456
            """);
        return 2;
    }

    private static async Task<int> RunAssignAsync(
        string[] args,
        IConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (args.Length != 2 || args[0] != "developer")
        {
            Console.Error.WriteLine("Usage: --cli assign developer EMAIL");
            return 2;
        }

        try
        {
            await DeveloperRoleAssignment.AssignAsync(args[1], configuration, cancellationToken);
            Console.WriteLine($"Developer role assigned to {args[1].Trim()}.");
            return 0;
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine($"assign: {exception.Message}");
            return 2;
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine($"assign: {exception.Message}");
            return 1;
        }
        catch (MySqlException exception)
        {
            Console.Error.WriteLine(
                $"assign: database operation failed (MySQL {exception.Number}, SQLSTATE {exception.SqlState}); no role assignment was committed.");
            return 1;
        }
    }

    private static async Task<int> RunDummyAsync(
        string[] args,
        PalsDataStore store,
        CancellationToken cancellationToken)
    {
        if (args.Length == 1 && args[0] == "list")
        {
            var accounts = await store.ListDummyAccountsAsync(cancellationToken);
            Console.WriteLine("{0,-8} {1,-38} {2,-30} {3,-24} {4,-20} {5,-20} {6}",
                "ID", "EMAIL", "NAME", "ROLES", "CREATED (UTC)", "EXPIRES (UTC)", "STATUS");
            foreach (var account in accounts)
            {
                var status = account.IsExpired ? "EXPIRED" : account.Status.ToUpperInvariant();
                Console.WriteLine("{0,-8} {1,-38} {2,-30} {3,-24} {4,-20} {5,-20} {6}",
                    account.DummyId,
                    account.Email,
                    account.DisplayName,
                    string.Join(',', account.Roles),
                    account.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    account.ExpiresAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    status);
            }
            return 0;
        }

        if (args.Length == 3 && args[0] == "remove" && args[1] == "-ID")
        {
            if (!DummyAccountRules.IsValidId(args[2]))
                return DummyUsageError("ID must contain exactly six digits.");
            try
            {
                var removed = await store.RemoveDummyAccountAsync(args[2], cancellationToken);
                if (!removed)
                {
                    Console.Error.WriteLine($"Dummy account {args[2]} was not found; no regular account was changed.");
                    return 1;
                }
                Console.WriteLine($"Dummy account {args[2]} removed and its sessions revoked.");
                return 0;
            }
            catch (InvalidOperationException exception)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
        }

        if (args.Length > 0 && args[0] == "create")
        {
            string? dummyId = null;
            string? name = null;
            var roleOptions = new List<string>();
            for (var index = 1; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "-ID" when dummyId is null && index + 1 < args.Length:
                        dummyId = args[++index];
                        break;
                    case "-n" or "-Name" when name is null && index + 1 < args.Length:
                        name = args[++index];
                        break;
                    case "-r" when index + 1 < args.Length:
                        roleOptions.Add(args[++index]);
                        break;
                    default:
                        return DummyUsageError($"Unrecognized or incomplete option: {args[index]}");
                }
            }

            if (!DummyAccountRules.IsValidId(dummyId))
                return DummyUsageError("ID must contain exactly six digits.");
            if (!DummyAccountRules.TryNormalizeName(name ?? "dummy", out var displayName))
                return DummyUsageError("Name must contain 1-30 letters, digits, spaces, hyphens, or underscores.");
            if (roleOptions.Count == 0) roleOptions.AddRange(["student", "admin"]);
            if (!DummyAccountRules.TryNormalizeRoles(roleOptions, out var roles))
                return DummyUsageError("Roles must be student, tutor, tutee, or admin.");

            var status = await store.CreateDummyAccountAsync(dummyId!, displayName, roles, cancellationToken);
            switch (status)
            {
                case DummyAccountCreateStatus.Created:
                    Console.WriteLine($"Dummy account created: {DummyAccountRules.EmailFromId(dummyId!)}; expires in 30 days.");
                    return 0;
                case DummyAccountCreateStatus.AlreadyExists:
                    Console.Error.WriteLine($"Dummy account {dummyId} already exists.");
                    return 1;
                case DummyAccountCreateStatus.Conflict:
                    Console.Error.WriteLine("The requested email or school ID belongs to an existing non-dummy account; nothing was changed.");
                    return 1;
                case DummyAccountCreateStatus.NoTutorSubject:
                    Console.Error.WriteLine("No active subject is available to verify this tutor dummy.");
                    return 1;
            }
        }

        return DummyUsageError();
    }

    private static int DummyUsageError(string? error = null)
    {
        if (!string.IsNullOrWhiteSpace(error)) Console.Error.WriteLine($"dummy: {error}");
        Console.Error.WriteLine("""
            Usage:
              dummy create -ID <six digits> [-n|-Name <name>] [-r <student|tutor|tutee|admin>]...
              dummy list
              dummy remove -ID <six digits>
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
        !account.IsDummy && !account.Roles.Any(role => role is "admin" or "developer");

    private static void WriteJson<T>(T value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));
}
