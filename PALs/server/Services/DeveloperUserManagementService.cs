using Palsys.Server.Data;
using Palsys.Server.Identity;

namespace Palsys.Server.Services;

public sealed class DeveloperUserManagementService(
    PalsDataStore dataStore,
    IDeveloperComposedEmailSender emailSender) : IDeveloperUserManagementService
{
    public async Task<DeveloperUserManagementProfileResponse?> GetProfileAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        var profile = await dataStore.GetUserManagementProfileAsync(userId, cancellationToken);
        if (profile is null) return null;
        return new DeveloperUserManagementProfileResponse(
            profile.Id,
            profile.Email,
            profile.DisplayName,
            profile.Status,
            DeveloperParticipantRolePolicy.GetRoleMode(profile.Roles),
            profile.Roles,
            profile.IsDummy,
            profile.AnonymizedAt is not null,
            profile.CreatedAt,
            profile.LastActivityAt,
            profile.DeletionRequestedAt,
            profile.AnonymizedAt,
            profile.RecentRequests.Select(request => new DeveloperRecentRequestResponse(
                request.Id,
                request.Subject,
                request.Topic,
                request.Status,
                request.PreferredFormat,
                request.RequestedHelp,
                request.CreatedAt)).ToArray());
    }

    public async Task<DeveloperUserRoleUpdateResult> UpdateRoleModeAsync(
        long actorUserId,
        long targetUserId,
        string? roleMode,
        CancellationToken cancellationToken)
    {
        if (!DeveloperParticipantRolePolicy.TryGetRoles(roleMode, out var roles))
            return new DeveloperUserRoleUpdateResult(DeveloperUserRoleUpdateStatus.InvalidRoleMode);

        var profile = await dataStore.GetUserManagementProfileAsync(targetUserId, cancellationToken);
        if (profile is null)
            return new DeveloperUserRoleUpdateResult(DeveloperUserRoleUpdateStatus.NotFound);
        if (profile.Roles.Any(role => role is "admin" or "developer"))
            return new DeveloperUserRoleUpdateResult(DeveloperUserRoleUpdateStatus.ProtectedAccount);
        if (profile.AnonymizedAt is not null || profile.DeletionRequestedAt is not null)
            return new DeveloperUserRoleUpdateResult(DeveloperUserRoleUpdateStatus.AccountUnavailable);

        var account = await dataStore.UpdateAccountAsync(actorUserId, targetUserId, null, roles, cancellationToken);
        return account is null
            ? new DeveloperUserRoleUpdateResult(DeveloperUserRoleUpdateStatus.AccountUnavailable)
            : new DeveloperUserRoleUpdateResult(DeveloperUserRoleUpdateStatus.Updated, account);
    }

    public Task<UserDeletionChallengeResult> CreateDeletionChallengeAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken) =>
        dataStore.CreateUserDeletionChallengeAsync(actorUserId, targetUserId, tokenHash, cancellationToken);

    public Task<UserDeletionMutationStatus> ConfirmDeletionAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken) =>
        dataStore.ConfirmUserDeletionAsync(actorUserId, targetUserId, tokenHash, cancellationToken);

    public async Task CancelDeletionChallengeAsync(
        long actorUserId,
        long targetUserId,
        byte[] tokenHash,
        CancellationToken cancellationToken)
    {
        await dataStore.CancelUserDeletionChallengeAsync(actorUserId, targetUserId, tokenHash, cancellationToken);
    }

    public Task<UserDeletionMutationStatus> RestoreDeletionAsync(
        long actorUserId,
        long targetUserId,
        CancellationToken cancellationToken) =>
        dataStore.RestoreUserDeletionAsync(actorUserId, targetUserId, cancellationToken);

    public async Task<DeveloperUserEmailStatus> SendEmailAsync(
        long actorUserId,
        long targetUserId,
        string subject,
        string body,
        CancellationToken cancellationToken)
    {
        var profile = await dataStore.GetUserManagementProfileAsync(targetUserId, cancellationToken);
        if (profile is null) return DeveloperUserEmailStatus.NotFound;
        if (profile.Roles.Any(role => role is "admin" or "developer"))
            return DeveloperUserEmailStatus.ProtectedAccount;
        if (profile.IsDummy || profile.AnonymizedAt is not null)
            return DeveloperUserEmailStatus.Unavailable;

        await emailSender.SendAsync(profile.Email, subject, body, cancellationToken);
        await dataStore.RecordAccountEmailSentAsync(actorUserId, targetUserId, cancellationToken);
        return DeveloperUserEmailStatus.Sent;
    }
}
