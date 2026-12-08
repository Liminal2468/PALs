using System.ComponentModel.DataAnnotations;
using Palsys.Server.Data;

namespace Palsys.Server.Services;

/// <summary>Provides privileged account management operations for the developer interface.</summary>
public interface IDeveloperUserManagementService
{
    Task<DeveloperUserManagementProfileResponse?> GetProfileAsync(long userId, CancellationToken cancellationToken);
    Task<DeveloperUserRoleUpdateResult> UpdateRoleModeAsync(
        long actorUserId,
        long targetUserId,
        string? roleMode,
        CancellationToken cancellationToken);
    Task<UserDeletionChallengeResult> CreateDeletionChallengeAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken);
    Task<UserDeletionMutationStatus> ConfirmDeletionAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken);
    Task CancelDeletionChallengeAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken);
    Task<UserDeletionMutationStatus> RestoreDeletionAsync(
        long actorUserId,
        long targetUserId,
        CancellationToken cancellationToken);
    Task<DeveloperUserEmailStatus> SendEmailAsync(
        long actorUserId,
        long targetUserId,
        string subject,
        string body,
        CancellationToken cancellationToken);
}

/// <summary>Profile fields shown in the developer account-management dialog.</summary>
public sealed record DeveloperUserManagementProfileResponse(
    long Id,
    string Email,
    string DisplayName,
    string AccountStatus,
    string RoleMode,
    IReadOnlyList<string> Roles,
    bool IsDummy,
    bool IsAnonymized,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastActivityAt,
    DateTimeOffset? DeletionRequestedAt,
    DateTimeOffset? AnonymizedAt,
    IReadOnlyList<DeveloperRecentRequestResponse> RecentRequests);

/// <summary>A learning request shown in a user's recent-requests table.</summary>
public sealed record DeveloperRecentRequestResponse(
    long Id,
    string Subject,
    string? Topic,
    string Status,
    string PreferredFormat,
    string? RequestedHelp,
    DateTimeOffset CreatedAt);

/// <summary>Sets the tutor/tutee access mode for a student account.</summary>
public sealed record UpdateDeveloperUserRoleRequest
{
    /// <summary>One of tutor, tutee, or hybrid.</summary>
    [Required, RegularExpression("^(tutor|tutee|hybrid)$")]
    public required string RoleMode { get; init; }
}

/// <summary>Composes a plain-text message for the student's saved email address.</summary>
public sealed record DeveloperUserEmailRequest
{
    /// <summary>Email subject.</summary>
    [Required, StringLength(120, MinimumLength = 1), RegularExpression("^[^\\r\\n]+$")]
    public required string Subject { get; init; }

    /// <summary>Plain-text email body.</summary>
    [Required, StringLength(10_000, MinimumLength = 1)]
    public required string Body { get; init; }
}

/// <summary>Supplies a replay-protected authenticator code before deletion.</summary>
public sealed record DeveloperDeletionMfaRequest
{
    /// <summary>Six-to-eight digit authenticator code.</summary>
    [Required, StringLength(8, MinimumLength = 6), RegularExpression("^[0-9 ]+$")]
    public required string Code { get; init; }
}

/// <summary>Confirms a pending account deletion challenge.</summary>
public sealed record ConfirmDeveloperUserDeletionRequest
{
    /// <summary>One-time challenge returned after successful MFA verification.</summary>
    [Required, StringLength(128, MinimumLength = 32)]
    public required string Challenge { get; init; }
}

/// <summary>One-time deletion confirmation details returned after MFA step-up.</summary>
public sealed record DeveloperUserDeletionChallengeResponse(
    string Challenge,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

public enum DeveloperUserRoleUpdateStatus
{
    Updated,
    NotFound,
    InvalidRoleMode,
    ProtectedAccount,
    AccountUnavailable,
}

public sealed record DeveloperUserRoleUpdateResult(
    DeveloperUserRoleUpdateStatus Status,
    PalsAccountSummary? Account = null);

public enum DeveloperUserEmailStatus
{
    Sent,
    NotFound,
    ProtectedAccount,
    Unavailable,
}
