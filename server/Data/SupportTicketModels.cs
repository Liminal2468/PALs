namespace Palsys.Server.Data;

/// <summary>One staff account a learner may choose for a support ticket.</summary>
public sealed record SupportStaffAgent(long Id, string DisplayName, string Role);

/// <summary>A support ticket summary visible to its requester or PALs staff.</summary>
public sealed record SupportTicketSummary(
    long Id,
    string Category,
    string Subject,
    string TicketStatus,
    long RequesterUserId,
    string RequesterName,
    long? AssignedStaffUserId,
    string? AssignedStaffName,
    string? AssignedStaffRole,
    string LastMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A message in a support ticket conversation.</summary>
public sealed record SupportTicketMessage(
    long Id,
    long SenderUserId,
    string SenderName,
    string SenderRole,
    string MessageBody,
    DateTimeOffset SentAt,
    bool IsSupportStaff);

/// <summary>A ticket summary and its chronological message history.</summary>
public sealed record SupportTicketThread(
    SupportTicketSummary Ticket,
    IReadOnlyList<SupportTicketMessage> Messages);

/// <summary>The selected staff recipient for a newly created support ticket.</summary>
public sealed record SupportTicketCreation(
    long Id,
    SupportStaffAgent AssignedStaff);

public static class SupportTicketRules
{
    private static readonly string[] EligibleRoles = ["admin", "developer", "tutor"];

    public static bool IsEligibleStaff(PalsAccountSummary account) =>
        account.Status.Equals("active", StringComparison.OrdinalIgnoreCase)
        && !account.IsDummy
        && account.Roles.Any(role => EligibleRoles.Contains(role, StringComparer.OrdinalIgnoreCase));

    public static string? StaffRole(PalsAccountSummary account) =>
        EligibleRoles.FirstOrDefault(role =>
            account.Roles.Contains(role, StringComparer.OrdinalIgnoreCase));
}
