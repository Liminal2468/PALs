using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Amazon.Runtime;
using Palsys.Server.Data;
using Palsys.Server.Identity;
using Palsys.Server.Services;

namespace Palsys.Server.Controllers;

[ApiController]
[Route("dev")]
public sealed class DeveloperController : ControllerBase
{
    private readonly DeveloperIdentityStore identityStore;
    private readonly SignInManager<PalIdentityUser> signInManager;
    private readonly UserManager<PalIdentityUser> userManager;
    private readonly MatchingAlgorithmRegistry matchingAlgorithms;
    private readonly ILogger<DeveloperController> logger;
    private readonly PalsDataStore dataStore;
    private readonly ResourceFileStorage resourceFiles;
    private readonly IDeveloperUserManagementService userManagement;

    public DeveloperController(
        DeveloperIdentityStore identityStore,
        SignInManager<PalIdentityUser> signInManager,
        UserManager<PalIdentityUser> userManager,
        MatchingAlgorithmRegistry matchingAlgorithms,
        ILogger<DeveloperController> logger,
        PalsDataStore dataStore,
        ResourceFileStorage resourceFiles,
        IDeveloperUserManagementService userManagement)
    {
        this.identityStore = identityStore;
        this.signInManager = signInManager;
        this.userManager = userManager;
        this.matchingAlgorithms = matchingAlgorithms;
        this.logger = logger;
        this.dataStore = dataStore;
        this.resourceFiles = resourceFiles;
        this.userManagement = userManagement;
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
            return Unauthorized(new { error = new { code = "invalid_credentials", message = "Developer email or password is incorrect." } });
        DeveloperCredential? account;
        try
        {
            account = await identityStore.FindEligibleAsync(request.Email, cancellationToken);
        }
        catch (MySqlConnector.MySqlException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = new { code = "database_identity_unavailable", message = "Developer identity storage is unavailable." } });
        }
        if (account is null || account.Role is not ("admin" or "developer"))
            return Unauthorized(new { error = new { code = "invalid_credentials", message = "Developer email or password is incorrect." } });

        if (identityStore.RequiresMfa(account) && !account.TwoFactorEnabled)
        {
            var authenticated = await identityStore.AuthenticateAsync(request.Email, request.Password, cancellationToken);
            if (authenticated is null)
                return Unauthorized(new { error = new { code = "invalid_credentials", message = "Developer email or password is incorrect." } });

            await signInManager.SignInWithClaimsAsync(
                authenticated.User,
                DeveloperSessionPolicy.CreateMfaSetupProperties(
                    DateTimeOffset.UtcNow,
                    authenticated.TemporaryAccessExpiresAt),
                DeveloperSessionPolicy.MfaSetupClaimsFor(authenticated.TemporaryAccessExpiresAt));
            return Ok(new { data = new { status = "mfa_setup_required", email = authenticated.Email } });
        }

        var result = await signInManager.PasswordSignInAsync(account.User, request.Password, isPersistent: false, lockoutOnFailure: true);
        if (result.RequiresTwoFactor)
            return Ok(new { data = new { status = "mfa_required", email = account.Email } });
        if (result.IsLockedOut)
            return Unauthorized(new { error = new { code = "invalid_credentials", message = "Developer email or password is incorrect." } });
        if (!result.Succeeded)
            return Unauthorized(new { error = new { code = "invalid_credentials", message = "Developer email or password is incorrect." } });
        return Ok(new { data = new { status = "authenticated", email = account.Email, role = account.Role } });
    }

    [HttpPost("mfa/verify")]
    public async Task<IActionResult> VerifyMfa([FromBody] MfaCodeRequest? request, CancellationToken cancellationToken)
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null || request is null)
            return Unauthorized(new { error = new { code = "mfa_session_expired", message = "Start developer sign-in again." } });

        DeveloperCredential? account;
        try
        {
            account = await identityStore.FindEligibleAsync(user.Email ?? "", cancellationToken);
            if (account is null || !await identityStore.VerifyAuthenticatorCodeAsync(user, request.Code, cancellationToken))
                return Unauthorized(new { error = new { code = "invalid_mfa_code", message = "The authenticator code is incorrect or has expired." } });
        }
        catch (MySqlConnector.MySqlException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = new { code = "database_identity_unavailable", message = "Developer identity storage is unavailable." } });
        }

        var result = await signInManager.TwoFactorSignInAsync(
            TokenOptions.DefaultAuthenticatorProvider,
            DeveloperIdentityStore.NormalizeCode(request.Code)!,
            isPersistent: false,
            rememberClient: false);
        if (!result.Succeeded)
            return Unauthorized(new { error = new { code = "invalid_mfa_code", message = "The authenticator code is incorrect or has expired." } });

        await signInManager.SignInWithClaimsAsync(
            account.User,
            DeveloperSessionPolicy.CreateTrustedSessionProperties(
                DateTimeOffset.UtcNow,
                account.TemporaryAccessExpiresAt),
            DeveloperSessionPolicy.TrustedMfaClaimsFor(account.TemporaryAccessExpiresAt));
        return Ok(new { data = new { status = "authenticated", email = account.Email, role = account.Role } });
    }

    [HttpGet("session")]
    public IActionResult Session()
    {
        return CurrentIdentity(out var email, out var role)
            ? Ok(new { data = new { status = "authenticated", email, role, isPrivileged = DeveloperRolePolicy.IsPrivileged(User) } })
            : Unauthorized(new { error = new { code = "authentication_required", message = "Developer sign-in is required." } });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await signInManager.SignOutAsync();
        return Ok(new { data = new { status = "signed_out" } });
    }

    [HttpGet("profile")]
    public IActionResult Profile()
    {
        if (!CurrentIdentity(out var email, out var role)) return Unauthorized(new { error = new { code = "authentication_required", message = "Developer sign-in is required." } });
        return Ok(new { data = new { email, display_name = email, role, environment = "local" } });
    }

    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        var users = (await dataStore.ListAccountSummariesAsync(cancellationToken))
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
        return Ok(new { items = users });
    }

    [HttpGet("users/{id:long}/profile")]
    public async Task<IActionResult> UserProfile(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var profile = await dataStore.GetReportedUserProfileAsync(id, cancellationToken);
            return profile is null
                ? NotFound(new { error = new { code = "user_not_found", message = "The user profile was not found." } })
                : Ok(new { profile });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer user profile lookup failed for {UserId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "user_profile_unavailable", message = "The user profile is currently unavailable." },
            });
        }
    }

    [HttpGet("users/{id:long}/management-profile")]
    [EndpointSummary("Get a student's account-management profile")]
    [EndpointDescription("Returns account activity, saved tutor/tutee roles, deletion state, and recent learning requests.")]
    [ProducesResponseType(typeof(DeveloperUserManagementProfileResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> UserManagementProfile(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var profile = await userManagement.GetProfileAsync(id, cancellationToken);
            return profile is null
                ? Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found")
                : Ok(profile);
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer user management profile lookup failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "User profile unavailable",
                detail: "The user profile is currently unavailable.");
        }
    }

    [HttpPatch("users/{id:long}/roles")]
    [EndpointSummary("Update a student's tutor/tutee role mode")]
    [EndpointDescription("Updates the student's saved tutor, tutee, or hybrid role selection.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> UpdateUserRoleMode(
        long id,
        [FromBody] UpdateDeveloperUserRoleRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null || !DeveloperParticipantRolePolicy.TryGetRoles(request.RoleMode, out _))
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid role mode",
                detail: "Choose tutor, tutee, or hybrid.");

        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Administrator account unavailable",
                    detail: "The signed-in developer is not linked to an active PALs administrator account.");
            var result = await userManagement.UpdateRoleModeAsync(actor.Id, id, request.RoleMode, cancellationToken);
            return result.Status switch
            {
                DeveloperUserRoleUpdateStatus.Updated =>
                    Ok(new { status = "updated", roleMode = request.RoleMode, roles = result.Account!.Roles }),
                DeveloperUserRoleUpdateStatus.NotFound =>
                    Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found"),
                DeveloperUserRoleUpdateStatus.ProtectedAccount =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "Privileged accounts cannot be changed here"),
                DeveloperUserRoleUpdateStatus.AccountUnavailable =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "This account is unavailable for role changes"),
                _ => Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid role mode"),
            };
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer user role update failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Role update unavailable",
                detail: "The user roles could not be updated.");
        }
    }

    [HttpPost("users/{id:long}/deletion/challenge")]
    [EnableRateLimiting("authentication")]
    [EndpointSummary("Verify MFA before scheduling account deletion")]
    [EndpointDescription("Verifies a replay-protected authenticator code and returns a short-lived, one-time deletion challenge.")]
    [ProducesResponseType(typeof(DeveloperUserDeletionChallengeResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateUserDeletionChallenge(
        long id,
        [FromBody] DeveloperDeletionMfaRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var identityUser = await userManager.GetUserAsync(User);
            if (identityUser is null
                || !identityUser.TwoFactorEnabled
                || request is null
                || !await identityStore.VerifyAuthenticatorCodeAsync(identityUser, request.Code, cancellationToken))
            {
                return Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "MFA verification failed",
                    detail: "The authenticator code is incorrect, expired, or already used.");
            }

            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Administrator account unavailable",
                    detail: "The signed-in developer is not linked to an active PALs administrator account.");

            var challenge = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .Replace("+", "-", StringComparison.Ordinal)
                .Replace("/", "_", StringComparison.Ordinal)
                .TrimEnd('=');
            var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(challenge));
            var result = await userManagement.CreateDeletionChallengeAsync(actor.Id, id, tokenHash, cancellationToken);
            return result.Status switch
            {
                UserDeletionMutationStatus.Started =>
                    Ok(new DeveloperUserDeletionChallengeResponse(challenge, result.CreatedAt!.Value, result.ExpiresAt!.Value)),
                UserDeletionMutationStatus.NotFound =>
                    Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found"),
                UserDeletionMutationStatus.ProtectedAccount =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "Privileged accounts cannot be deleted here"),
                UserDeletionMutationStatus.AlreadyScheduled =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "Account deletion is already scheduled"),
                UserDeletionMutationStatus.AlreadyFinalized =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "This account has already been anonymized"),
                _ => Problem(statusCode: StatusCodes.Status409Conflict, title: "This account is not eligible for deletion"),
            };
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer account deletion challenge creation failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Deletion challenge unavailable",
                detail: "The account deletion challenge could not be created.");
        }
    }

    [HttpPost("users/{id:long}/deletion/confirm")]
    [EndpointSummary("Schedule account deletion after the confirmation delay")]
    [EndpointDescription("Consumes the MFA challenge after the server-enforced ten-second confirmation delay, disables the account, and revokes its sessions.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ConfirmUserDeletion(
        long id,
        [FromBody] ConfirmDeveloperUserDeletionRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A deletion challenge is required");

        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Administrator account unavailable",
                    detail: "The signed-in developer is not linked to an active PALs administrator account.");
            var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(request.Challenge));
            var result = await userManagement.ConfirmDeletionAsync(actor.Id, id, tokenHash, cancellationToken);
            return result switch
            {
                UserDeletionMutationStatus.Completed =>
                    Ok(new { status = "scheduled", retentionDays = 30 }),
                UserDeletionMutationStatus.NotFound =>
                    Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found"),
                UserDeletionMutationStatus.TooSoon =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "Wait ten seconds before confirming"),
                UserDeletionMutationStatus.InvalidChallenge =>
                    Problem(statusCode: StatusCodes.Status400BadRequest, title: "The deletion challenge is invalid or expired"),
                UserDeletionMutationStatus.AlreadyFinalized =>
                    Problem(statusCode: StatusCodes.Status409Conflict, title: "This account has already been anonymized"),
                _ => Problem(statusCode: StatusCodes.Status409Conflict, title: "This account is no longer eligible for deletion"),
            };
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer account deletion confirmation failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Account deletion unavailable",
                detail: "The account could not be disabled.");
        }
    }

    [HttpPost("users/{id:long}/deletion/cancel")]
    [EndpointSummary("Cancel a pending account deletion challenge")]
    [EndpointDescription("Revokes the one-time MFA challenge without scheduling deletion.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CancelUserDeletionChallenge(
        long id,
        [FromBody] ConfirmDeveloperUserDeletionRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A deletion challenge is required");

        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Administrator account unavailable",
                    detail: "The signed-in developer is not linked to an active PALs administrator account.");
            var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(request.Challenge));
            await userManagement.CancelDeletionChallengeAsync(actor.Id, id, tokenHash, cancellationToken);
            return Ok(new { status = "cancelled" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer account deletion challenge cancellation failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Deletion challenge unavailable",
                detail: "The deletion challenge could not be revoked.");
        }
    }

    [HttpPost("users/{id:long}/restore")]
    [EndpointSummary("Re-enable an account during its 30-day recovery period")]
    [EndpointDescription("Restores access to an account whose deletion is scheduled but which has not yet been anonymized.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RestoreUserDeletion(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Administrator account unavailable",
                    detail: "The signed-in developer is not linked to an active PALs administrator account.");
            var result = await userManagement.RestoreDeletionAsync(actor.Id, id, cancellationToken);
            return result switch
            {
                UserDeletionMutationStatus.Completed => Ok(new { status = "active" }),
                UserDeletionMutationStatus.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found"),
                UserDeletionMutationStatus.AlreadyFinalized => Problem(statusCode: StatusCodes.Status409Conflict, title: "This account has already been anonymized"),
                UserDeletionMutationStatus.RecoveryExpired => Problem(statusCode: StatusCodes.Status409Conflict, title: "The 30-day recovery period has ended"),
                _ => Problem(statusCode: StatusCodes.Status409Conflict, title: "This account has no pending deletion to restore"),
            };
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer account restoration failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Account restoration unavailable",
                detail: "The account could not be re-enabled.");
        }
    }

    [HttpPost("users/{id:long}/email")]
    [EndpointSummary("Email a student at their saved account address")]
    [EndpointDescription("Sends an escaped plain-text message through AWS SES from noreply@noteriety.top; the recipient is always taken from the saved account.")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SendUserEmail(
        long id,
        [FromBody] DeveloperUserEmailRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null || string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Body))
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Subject and message are required");

        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "Administrator account unavailable",
                    detail: "The signed-in developer is not linked to an active PALs administrator account.");
            var result = await userManagement.SendEmailAsync(actor.Id, id, request.Subject, request.Body, cancellationToken);
            return result switch
            {
                DeveloperUserEmailStatus.Sent => Ok(new { status = "sent" }),
                DeveloperUserEmailStatus.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "User not found"),
                DeveloperUserEmailStatus.ProtectedAccount => Problem(statusCode: StatusCodes.Status409Conflict, title: "Privileged accounts cannot be emailed from this form"),
                _ => Problem(statusCode: StatusCodes.Status409Conflict, title: "Email is unavailable for this account"),
            };
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer account email action failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Email request unavailable",
                detail: "The email request could not be completed.");
        }
        catch (AmazonClientException exception)
        {
            logger.LogError(exception, "AWS SES account email delivery failed for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Email delivery unavailable",
                detail: "AWS SES could not send the email.");
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError(exception, "AWS SES account email is not configured for {UserId}", id);
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Email delivery unavailable",
                detail: "Email delivery is not configured.");
        }
    }

    [HttpPatch("users/{id:long}/status")]
    public async Task<IActionResult> UpdateUserStatus(
        long id,
        [FromBody] DeveloperUserStatusRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request?.AccountStatus is not ("active" or "suspended"))
            return BadRequest(new { error = new { code = "invalid_account_status", message = "Choose active or suspended." } });

        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Conflict(new { error = new { code = "moderation_actor_unavailable", message = "The signed-in developer is not linked to a PALs account." } });
            var target = await dataStore.FindAccountSummaryAsync(id, cancellationToken);
            if (target is null)
                return NotFound(new { error = new { code = "user_not_found", message = "The user account was not found." } });
            if (target.Roles.Any(role => role is "admin" or "developer"))
                return Conflict(new { error = new { code = "privileged_account_protected", message = "Privileged accounts cannot be suspended from the Reports menu." } });

            var updated = await dataStore.UpdateAccountAsync(actor.Id, id, request.AccountStatus, null, cancellationToken);
            return updated is null
                ? NotFound(new { error = new { code = "user_not_found", message = "The user account was not found." } })
                : Ok(new { account = new { updated.Id, updated.DisplayName, updated.Status } });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer user status update failed for {UserId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "user_status_unavailable", message = "The user account could not be updated." },
            });
        }
    }

    [HttpPost("users/{id:long}/chat-mute")]
    public async Task<IActionResult> MuteUser(
        long id,
        [FromBody] DeveloperReportActionRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null || request.ReportId <= 0)
            return BadRequest(new { error = new { code = "invalid_report_action", message = "A valid report ID is required." } });
        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Conflict(new { error = new { code = "moderation_actor_unavailable", message = "The signed-in developer is not linked to a PALs account." } });
            var changed = await dataStore.SetUserChatMuteAsync(id, actor.Id, request.ReportId, true, cancellationToken);
            return changed
                ? Ok(new { status = "muted", durationHours = 24 })
                : NotFound(new { error = new { code = "report_target_not_found", message = "The report or reported user was not found." } });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer chat mute failed for {UserId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "chat_mute_unavailable", message = "The user could not be muted." },
            });
        }
    }

    [HttpDelete("users/{id:long}/chat-mute")]
    public async Task<IActionResult> UnmuteUser(
        long id,
        [FromQuery] long reportId,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (reportId <= 0)
            return BadRequest(new { error = new { code = "invalid_report_action", message = "A valid report ID is required." } });
        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Conflict(new { error = new { code = "moderation_actor_unavailable", message = "The signed-in developer is not linked to a PALs account." } });
            var changed = await dataStore.SetUserChatMuteAsync(id, actor.Id, reportId, false, cancellationToken);
            return changed
                ? Ok(new { status = "unmuted" })
                : NotFound(new { error = new { code = "report_target_not_found", message = "The report or reported user was not found." } });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer chat unmute failed for {UserId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "chat_unmute_unavailable", message = "The user could not be unmuted." },
            });
        }
    }

    [HttpGet("database")]
    public async Task<IActionResult> Database(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var overview = await dataStore.GetDatabaseOverviewAsync(cancellationToken);
            return Ok(new
            {
                data = new
                {
                    status = "ready",
                    engine = "MariaDB / MySQL",
                    overview.ServerVersion,
                    overview.TableCount,
                    tables = overview.Tables,
                    checkedAt = DateTimeOffset.UtcNow,
                },
            });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer database diagnostics failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "database_unavailable", message = "Database diagnostics are currently unavailable." },
            });
        }
    }

    [HttpGet("database/tables/{tableName}")]
    public async Task<IActionResult> DatabaseTable(
        string tableName,
        [FromQuery] int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (page is < 1 or > 1000)
            return BadRequest(new { error = new { code = "invalid_database_page", message = "Choose a database page from 1 to 1000." } });

        try
        {
            var result = await dataStore.GetDatabaseTablePageAsync(tableName, page, cancellationToken);
            return result is null
                ? NotFound(new { error = new { code = "database_table_unavailable", message = "That table is not available in the read-only browser." } })
                : Ok(new { data = result });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer database table read failed for {TableName}", tableName);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "database_table_unavailable", message = "The table could not be read right now." },
            });
        }
    }

    [HttpGet("resources")]
    public async Task<IActionResult> Resources(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var resources = await dataStore.ListResourcesForDeveloperAsync(cancellationToken);
            return Ok(new { items = resources, limit = 100 });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resources_unavailable", message = "The resource list is currently unavailable." },
            });
        }
    }

    [HttpPost("resources")]
    public async Task<IActionResult> CreateResource(
        [FromBody] DeveloperResourceRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null || !ResourceMetadataRules.IsValidTitle(request.Title)
            || request.Description?.Length > 4000
            || !ResourceMetadataRules.IsSafeResourceUrl(request.ResourceUrl))
        {
            return BadRequest(new { error = new { code = "invalid_resource", message = "Provide a valid resource title, description, and HTTP(S) URL." } });
        }

        var type = ResourceMetadataRules.NormalizeResourceType(request.ResourceType, null, request.ResourceUrl);
        var visibility = ResourceMetadataRules.NormalizeVisibility(request.Visibility ?? "private");
        var status = request.Status ?? "active";
        if (!ResourceMetadataRules.IsAllowedResourceType(type)
            || visibility.Length == 0
            || status is not ("active" or "archived"))
            return BadRequest(new { error = new { code = "invalid_resource_metadata", message = "The resource type, visibility, or status is invalid." } });

        try
        {
            var owner = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (owner is null)
                return Conflict(new { error = new { code = "resource_owner_unavailable", message = "The signed-in developer account is not linked to an active PALs administrator account." } });
            var id = await dataStore.CreateResourceAsync(
                owner.Id,
                request.Title!.Trim(),
                request.Description,
                type,
                request.ResourceUrl,
                visibility,
                status,
                null,
                null,
                null,
                null,
                "Developer submitted resource for moderation.",
                cancellationToken);
            return StatusCode(StatusCodes.Status201Created, new { id, status = "created", moderation = "pending" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource creation failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_create_unavailable", message = "The resource could not be saved." },
            });
        }
    }

    [HttpPost("resources/upload")]
    [RequestSizeLimit(52_500_000)]
    public async Task<IActionResult> UploadResource(
        [FromForm] DeveloperResourceUploadRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null || !ResourceMetadataRules.IsValidTitle(request.Title)
            || request.Description?.Length > 4000)
            return BadRequest(new { error = new { code = "invalid_resource", message = "Provide a valid resource title and description." } });
        if (!ResourceFileStorage.TryDescribe(request.File, out var descriptor, out var fileError))
            return BadRequest(new { error = new { code = "invalid_resource_file", message = fileError } });

        var type = ResourceMetadataRules.NormalizeResourceType(request.ResourceType, descriptor!.OriginalFileName, null);
        var visibility = ResourceMetadataRules.NormalizeVisibility(request.Visibility ?? "private");
        var status = request.Status ?? "active";
        if (!ResourceMetadataRules.IsAllowedResourceType(type)
            || visibility.Length == 0
            || status is not ("active" or "archived"))
            return BadRequest(new { error = new { code = "invalid_resource_metadata", message = "The resource type, visibility, or status is invalid." } });

        try
        {
            var owner = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (owner is null)
                return Conflict(new { error = new { code = "resource_owner_unavailable", message = "The signed-in developer account is not linked to an active PALs administrator account." } });
            var storageKey = await resourceFiles.SaveAsync(request.File!, descriptor, cancellationToken);
            try
            {
                var id = await dataStore.CreateResourceAsync(
                    owner.Id,
                    request.Title!.Trim(),
                    request.Description,
                    type,
                    null,
                    visibility,
                    status,
                    storageKey,
                    descriptor.OriginalFileName,
                    descriptor.ContentType,
                    request.File!.Length,
                    "Developer uploaded resource for moderation.",
                    cancellationToken);
                return StatusCode(StatusCodes.Status201Created, new { id, status = "created", moderation = "pending" });
            }
            catch (MySqlConnector.MySqlException exception)
            {
                resourceFiles.Delete(storageKey);
                logger.LogError(exception, "Developer resource file metadata creation failed");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    error = new { code = "resource_upload_unavailable", message = "The uploaded resource could not be saved." },
                });
            }
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource owner lookup failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_owner_unavailable", message = "The resource owner could not be verified." },
            });
        }
    }

    [HttpPatch("resources/{id:long}")]
    public async Task<IActionResult> UpdateResource(
        long id,
        [FromBody] DeveloperResourceRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request is null || request.Title is not null && !ResourceMetadataRules.IsValidTitle(request.Title)
            || request.Description?.Length > 4000
            || request.ResourceUrl is not null && !ResourceMetadataRules.IsSafeResourceUrl(request.ResourceUrl))
            return BadRequest(new { error = new { code = "invalid_resource", message = "The resource title, description, or URL is invalid." } });
        var visibility = request.Visibility is null ? null : ResourceMetadataRules.NormalizeVisibility(request.Visibility);
        var type = request.ResourceType is null
            ? null
            : ResourceMetadataRules.NormalizeResourceType(request.ResourceType, null, request.ResourceUrl);
        if (visibility is ""
            || type is not null && !ResourceMetadataRules.IsAllowedResourceType(type)
            || request.Status is not null && request.Status is not ("active" or "archived"))
            return BadRequest(new { error = new { code = "invalid_resource_metadata", message = "The resource type or visibility is invalid." } });

        try
        {
            if (request.ResourceUrl is not null)
            {
                var existing = await dataStore.QueryAsync(
                    "SELECT file_storage_key FROM resources WHERE id = @id LIMIT 1",
                    cancellationToken,
                    ("@id", id));
                if (existing.Count == 0)
                    return NotFound(new { error = new { code = "resource_not_found", message = "The resource was not found." } });
                if (!string.IsNullOrWhiteSpace(Convert.ToString(existing[0]["file_storage_key"])))
                    return BadRequest(new { error = new { code = "resource_source_immutable", message = "Uploaded files cannot be replaced with a link." } });
            }
            var changed = await dataStore.ExecuteAsync("""
                UPDATE resources
                SET title = COALESCE(@title, title),
                    description = COALESCE(@description, description),
                    resource_url = COALESCE(@url, resource_url),
                    resource_type = COALESCE(@type, resource_type),
                    visibility = COALESCE(@visibility, visibility),
                    status = COALESCE(@status, status),
                    moderation_status = 'pending'
                WHERE id = @id
                """, cancellationToken,
                ("@title", request.Title?.Trim()),
                ("@description", request.Description),
                ("@url", request.ResourceUrl),
                ("@type", type),
                ("@visibility", visibility),
                ("@status", request.Status),
                ("@id", id));
            if (changed == 0)
                return NotFound(new { error = new { code = "resource_not_found", message = "The resource was not found." } });
            return Ok(new { status = "updated", moderation = "pending" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource update failed for {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_update_unavailable", message = "The resource could not be updated." },
            });
        }
    }

    [HttpPatch("resources/{id:long}/status")]
    public async Task<IActionResult> UpdateResourceStatus(
        long id,
        [FromBody] DeveloperResourceStatusRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (request?.Status is not ("active" or "archived"))
            return BadRequest(new { error = new { code = "invalid_resource_status", message = "Choose active or archived status." } });
        try
        {
            var changed = await dataStore.ExecuteAsync(
                "UPDATE resources SET status = @status WHERE id = @id",
                cancellationToken,
                ("@status", request.Status),
                ("@id", id));
            return changed == 0
                ? NotFound(new { error = new { code = "resource_not_found", message = "The resource was not found." } })
                : Ok(new { status = request.Status });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource status update failed for {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_update_unavailable", message = "The resource status could not be changed." },
            });
        }
    }

    [HttpDelete("resources/{id:long}")]
    public async Task<IActionResult> DeleteResource(
        long id,
        [FromBody] DeveloperResourceDeleteRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Conflict(new { error = new { code = "resource_actor_unavailable", message = "The signed-in developer is not linked to a PALs account." } });
            var removal = await dataStore.RemoveResourceAsync(
                id,
                null,
                actor.Id,
                request?.ConfirmationName,
                "Developer removed the resource.",
                cancellationToken);
            if (removal.Status == ResourceRemovalStatus.NotFound)
                return NotFound(new { error = new { code = "resource_not_found", message = "The resource was not found." } });
            if (removal.Status == ResourceRemovalStatus.ConfirmationMismatch)
                return Conflict(new { error = new { code = "resource_name_confirmation_required", message = "Type the exact resource name to confirm deletion." } });
            if (!string.IsNullOrWhiteSpace(removal.StorageKey)) resourceFiles.Delete(removal.StorageKey);
            return Ok(new { status = "deleted" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource deletion failed for {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_delete_unavailable", message = "The resource could not be deleted." },
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Developer resource file cleanup failed for {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_delete_cleanup_failed", message = "The resource was hidden but its file could not be removed from storage." },
            });
        }
    }

    [HttpGet("resources/{id:long}/file")]
    public async Task<IActionResult> DownloadResourceFile(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var rows = await dataStore.QueryAsync(
                "SELECT file_storage_key, original_file_name, content_type FROM resources WHERE id = @id LIMIT 1",
                cancellationToken,
                ("@id", id));
            if (rows.Count == 0 || string.IsNullOrWhiteSpace(Convert.ToString(rows[0]["file_storage_key"])))
                return NotFound(new { error = new { code = "resource_file_not_found", message = "The downloadable resource was not found." } });
            return File(
                resourceFiles.OpenRead(Convert.ToString(rows[0]["file_storage_key"])!),
                Convert.ToString(rows[0]["content_type"]) ?? "application/octet-stream",
                Convert.ToString(rows[0]["original_file_name"]) ?? "resource");
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer resource file lookup failed for {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_file_unavailable", message = "The resource file is currently unavailable." },
            });
        }
        catch (IOException exception)
        {
            logger.LogError(exception, "Developer resource file could not be opened for {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "resource_file_unavailable", message = "The resource file is currently unavailable." },
            });
        }
    }

    [HttpGet("requests")]
    public async Task<IActionResult> Requests(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListLearningRequestsForDeveloperAsync(cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer learning request listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "requests_unavailable", message = "Learning requests are currently unavailable." },
            });
        }
    }

    // TODO: notif - build the admin notification UI over this feed.
    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications(
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (limit is < 1 or > 200)
            return BadRequest(new { error = new { code = "invalid_notification_limit", message = "Notification limit must be between 1 and 200." } });
        var admin = await CurrentPalsResourceOwnerAsync(cancellationToken);
        if (admin is null)
            return Conflict(new { error = new { code = "admin_account_unavailable", message = "The signed-in developer is not linked to an administrator account." } });
        try
        {
            var feed = await dataStore.ListUserNotificationsAsync(
                admin.Id, limit, cancellationToken, includeMessageEvents: false);
            return Ok(new { items = feed.Items, unreadCount = feed.UnreadCount });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer notification listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "notifications_unavailable", message = "Notifications are currently unavailable." },
            });
        }
    }

    [HttpPatch("notifications/{id:long}/read")]
    public async Task<IActionResult> MarkNotificationRead(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (id <= 0)
            return BadRequest(new { error = new { code = "invalid_notification_id", message = "A valid notification ID is required." } });
        var admin = await CurrentPalsResourceOwnerAsync(cancellationToken);
        if (admin is null)
            return Conflict(new { error = new { code = "admin_account_unavailable", message = "The signed-in developer is not linked to an administrator account." } });
        try
        {
            if (!await dataStore.MarkUserNotificationReadAsync(admin.Id, id, cancellationToken))
                return NotFound(new { error = new { code = "notification_not_found", message = "The notification was not found." } });
            return Ok(new { id, read = true });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer notification update failed for {NotificationId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "notification_update_unavailable", message = "The notification could not be updated." },
            });
        }
    }

    [HttpGet("reports")]
    public async Task<IActionResult> Reports(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListUserReportsForDeveloperAsync(cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer user report listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "reports_unavailable", message = "User reports are currently unavailable." },
            });
        }
    }

    [HttpPost("reports/{id:long}/check")]
    public async Task<IActionResult> CheckReport(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Conflict(new { error = new { code = "moderation_actor_unavailable", message = "The signed-in developer is not linked to a PALs account." } });
            var exists = await dataStore.ReviewUserReportAsync(id, actor.Id, cancellationToken);
            return exists
                ? Ok(new { status = "reviewed" })
                : NotFound(new { error = new { code = "report_not_found", message = "The report was not found." } });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer report review failed for {ReportId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "report_review_unavailable", message = "The report could not be reviewed." },
            });
        }
    }

    [HttpGet("chat/moderation/logs")]
    public async Task<IActionResult> ChatModerationLogs(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListChatMessageLogsAsync(cancellationToken), containsMessageText = false });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer chat message log listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "chat_logs_unavailable", message = "Chat logs are currently unavailable." },
            });
        }
    }

    [HttpGet("chat/moderation/archives")]
    public async Task<IActionResult> ChatMessageArchives(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListUserArchivedChatMessagesAsync(cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer archived chat message listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "chat_archives_unavailable", message = "User-archived chat messages are currently unavailable." },
            });
        }
    }

    [HttpGet("chat/moderation/calls")]
    public async Task<IActionResult> ChatApiCalls(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListChatApiCallLogsAsync(cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer chat API call listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "chat_calls_unavailable", message = "Chat API call records are currently unavailable." },
            });
        }
    }

    [HttpGet("chat/moderation/violations")]
    public async Task<IActionResult> ChatModerationViolations(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListChatModerationViolationsAsync(cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer chat moderation violation listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "chat_violations_unavailable", message = "Chat moderation violations are currently unavailable." },
            });
        }
    }

    [HttpGet("chat/announcements")]
    public async Task<IActionResult> ChatAnnouncements(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListSystemAnnouncementsAsync(null, true, cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer system announcement listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "announcements_unavailable", message = "System announcements are currently unavailable." },
            });
        }
    }

    [HttpPost("chat/announcements")]
    public async Task<IActionResult> CreateChatAnnouncement(
        [FromBody] SystemAnnouncementRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        var title = request?.Title?.Trim();
        var message = request?.Message?.Trim();
        var audienceRole = request?.AudienceRole ?? "all_learners";
        if (string.IsNullOrWhiteSpace(title) || title.Length > 160
            || string.IsNullOrWhiteSpace(message) || message.Length > 4000
            || audienceRole is not ("all_learners" or "student" or "tutor" or "tutee"))
        {
            return BadRequest(new
            {
                error = new
                {
                    code = "invalid_announcement",
                    message = "Provide a title up to 160 characters, a message up to 4000 characters, and a valid learner audience.",
                },
            });
        }

        try
        {
            if (!CurrentIdentity(out var email, out _)) return AuthenticationRequired();
            var author = await dataStore.FindUserAsync(email, cancellationToken);
            if (author is null || author.Role is not ("admin" or "developer"))
                return Conflict(new { error = new { code = "announcement_author_unavailable", message = "The signed-in developer account is not linked to an active PALs administrator account." } });

            var id = await dataStore.CreateSystemAnnouncementAsync(
                author.Id,
                title,
                message,
                audienceRole,
                cancellationToken);
            return StatusCode(StatusCodes.Status201Created, new { id, status = "published" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer system announcement creation failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "announcement_create_unavailable", message = "The announcement could not be published." },
            });
        }
    }

    [HttpGet("chat/maintenance")]
    public async Task<IActionResult> ChatMaintenanceNotices(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new
            {
                items = await dataStore.ListMaintenanceNoticesAsync(activeOnly: false, limit: 100, cancellationToken),
            });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer maintenance notice listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "maintenance_notices_unavailable", message = "Maintenance notices are currently unavailable." },
            });
        }
    }

    [HttpGet("chat/maintenance/{id:long}", Name = nameof(GetChatMaintenanceNotice))]
    public async Task<IActionResult> GetChatMaintenanceNotice(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        if (id <= 0)
            return BadRequest(new { error = new { code = "invalid_maintenance_notice_id", message = "A valid maintenance notice ID is required." } });

        try
        {
            var notice = await dataStore.FindMaintenanceNoticeAsync(id, cancellationToken);
            return notice is null
                ? NotFound(new { error = new { code = "maintenance_notice_not_found", message = "The maintenance notice was not found." } })
                : Ok(notice);
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer maintenance notice lookup failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "maintenance_notices_unavailable", message = "Maintenance notices are currently unavailable." },
            });
        }
    }

    [HttpPost("chat/maintenance")]
    public async Task<IActionResult> CreateChatMaintenanceNotice(
        [FromBody] CreateMaintenanceNoticeRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        var message = request?.Message?.Trim();
        var now = DateTimeOffset.UtcNow;
        var validationError = MaintenanceNoticePolicy.Validate(
            message,
            request?.MaintenanceAt,
            request?.ExpiresAt,
            now);
        if (validationError is not null)
        {
            var validationMessage = validationError switch
            {
                "maintenance_message_required" => "Enter the maintenance notice text.",
                "maintenance_message_too_long" => $"The maintenance notice must be {MaintenanceNoticePolicy.MaximumMessageLength} characters or fewer.",
                "maintenance_time_must_be_future" => "Choose a future maintenance time.",
                "maintenance_expiry_must_be_future" => "Choose a future notice expiry time.",
                "maintenance_expiry_must_follow_start" => "The maintenance end time must be after its start time.",
                _ => "The maintenance notice is invalid.",
            };
            return BadRequest(new { error = new { code = validationError, message = validationMessage } });
        }

        try
        {
            if (!CurrentIdentity(out var email, out _)) return AuthenticationRequired();
            var author = await dataStore.FindUserAsync(email, cancellationToken);
            if (author is null || author.Role is not ("admin" or "developer"))
                return Conflict(new { error = new { code = "maintenance_notice_author_unavailable", message = "The signed-in developer account is not linked to an active PALs administrator account." } });

            var id = await dataStore.CreateMaintenanceNoticeAsync(
                author.Id,
                message!,
                request!.MaintenanceAt!.Value.UtcDateTime,
                request.ExpiresAt!.Value.UtcDateTime,
                cancellationToken);
            return CreatedAtAction(
                nameof(GetChatMaintenanceNotice),
                new { id },
                new { id, status = "published" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer maintenance notice creation failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "maintenance_notice_create_unavailable", message = "The maintenance notice could not be published." },
            });
        }
    }

    [HttpGet("support/tickets")]
    public async Task<IActionResult> SupportTickets(CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            return Ok(new { items = await dataStore.ListSupportTicketsAsync(null, cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer support ticket listing failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "support_tickets_unavailable", message = "Support tickets are currently unavailable." },
            });
        }
    }

    [HttpGet("support/tickets/{id:long}")]
    public async Task<IActionResult> SupportTicket(long id, CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        try
        {
            var thread = await dataStore.GetSupportTicketThreadAsync(id, null, cancellationToken);
            return thread is null
                ? NotFound(new { error = new { code = "support_ticket_not_found", message = "The support ticket was not found." } })
                : Ok(thread);
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer support ticket thread lookup failed for ticket {TicketId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "support_ticket_unavailable", message = "The support conversation is temporarily unavailable." },
            });
        }
    }

    [HttpPost("support/tickets/{id:long}/messages")]
    public async Task<IActionResult> ReplyToSupportTicket(
        long id,
        [FromBody] CreateSupportTicketMessageRequest? request,
        CancellationToken cancellationToken)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        var message = request?.Message?.Trim();
        if (string.IsNullOrWhiteSpace(message))
            return BadRequest(new { error = new { code = "support_message_required", message = "Enter a message before sending." } });
        if (message.Length > 4000)
            return BadRequest(new { error = new { code = "support_message_too_long", message = "Messages must be 4000 characters or fewer." } });

        try
        {
            var thread = await dataStore.GetSupportTicketThreadAsync(id, null, cancellationToken);
            if (thread is null)
                return NotFound(new { error = new { code = "support_ticket_not_found", message = "The support ticket was not found." } });
            if (thread.Ticket.TicketStatus is "resolved" or "closed")
                return Conflict(new { error = new { code = "support_ticket_closed", message = "This support ticket is closed." } });
            var author = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (author is null)
                return Conflict(new { error = new { code = "support_author_unavailable", message = "The signed-in administrator is not linked to an active PALs account." } });
            var added = await dataStore.AddSupportTicketMessageAsync(
                id,
                author.Id,
                message,
                isSupportStaff: true,
                cancellationToken);
            return added
                ? Ok(new { status = "sent" })
                : Conflict(new { error = new { code = "support_ticket_closed", message = "This support ticket can no longer receive messages." } });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Developer reply failed for support ticket {TicketId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "support_reply_unavailable", message = "Your reply could not be sent right now." },
            });
        }
    }

    [HttpGet("mfa")]
    public async Task<IActionResult> MfaStatus()
    {
        if (!CurrentIdentity(out var email, out var role)) return AuthenticationRequired();
        var user = await userManager.FindByEmailAsync(email);
        return user is null
            ? AuthenticationRequired()
            : Ok(new { data = new { email, role, enabled = user.TwoFactorEnabled, setupRequired = DeveloperSessionPolicy.IsMfaSetupPending(User), provider = "totp" } });
    }

    [HttpPost("mfa/setup")]
    public async Task<IActionResult> StartMfaSetup()
    {
        if (!CurrentIdentity(out var email, out _)) return AuthenticationRequired();
        var user = await userManager.FindByEmailAsync(email);
        if (user is null) return AuthenticationRequired();

        var key = await userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrWhiteSpace(key))
        {
            var reset = await userManager.ResetAuthenticatorKeyAsync(user);
            if (!reset.Succeeded)
                return StatusCode(StatusCodes.Status500InternalServerError, new { error = new { code = "mfa_setup_failed", message = "The authenticator setup could not be initialized." } });
            key = await userManager.GetAuthenticatorKeyAsync(user);
        }

        if (string.IsNullOrWhiteSpace(key))
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = new { code = "mfa_setup_failed", message = "The authenticator setup could not be initialized." } });

        var otpauthUri = BuildAuthenticatorUri(email, key);
        Response.Headers["Cache-Control"] = "no-store";
        return Ok(new
        {
            data = new
            {
                provider = "totp",
                issuer = "PALs",
                account = email,
                manualKey = key.Replace(" ", "", StringComparison.Ordinal),
                otpauthUri,
                qrCodeDataUri = AuthenticatorQrCode.CreateDataUri(otpauthUri),
                enabled = user.TwoFactorEnabled,
            },
        });
    }

    [HttpPost("mfa/confirm")]
    public async Task<IActionResult> ConfirmMfa([FromBody] MfaCodeRequest? request, CancellationToken cancellationToken)
    {
        if (!CurrentIdentity(out var email, out _)) return AuthenticationRequired();
        var user = await userManager.FindByEmailAsync(email);
        if (user is null) return AuthenticationRequired();
        var account = await identityStore.FindEligibleAsync(email, cancellationToken);
        if (account is null || account.User.Id != user.Id)
            return Unauthorized(new { error = new { code = "temporary_access_expired", message = "Developer access is unavailable or has expired." } });
        var hasPassword = await userManager.HasPasswordAsync(user);
        if (!hasPassword)
            return Conflict(new { error = new { code = "password_required", message = "Set an account password before enabling TOTP." } });
        if (!await identityStore.VerifyAuthenticatorCodeAsync(user, request?.Code, cancellationToken, requireEnabled: false))
            return Unauthorized(new { error = new { code = "invalid_mfa_code", message = "The authenticator code is incorrect or has expired." } });

        var enabled = await userManager.SetTwoFactorEnabledAsync(user, true);
        if (!enabled.Succeeded)
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = new { code = "mfa_setup_failed", message = "The authenticator could not be enabled." } });

        var recoveryCodes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        if (DeveloperSessionPolicy.IsMfaSetupPending(User))
        {
            await signInManager.SignInWithClaimsAsync(
                user,
                DeveloperSessionPolicy.CreateTrustedSessionProperties(
                    DateTimeOffset.UtcNow,
                    account.TemporaryAccessExpiresAt),
                DeveloperSessionPolicy.TrustedMfaClaimsFor(account.TemporaryAccessExpiresAt));
        }
        return Ok(new { data = new { enabled = true, recoveryCodes } });
    }

    [HttpPost("mfa/disable")]
    public async Task<IActionResult> DisableMfa([FromBody] MfaCodeRequest? request, CancellationToken cancellationToken)
    {
        if (!CurrentIdentity(out var email, out _)) return AuthenticationRequired();
        var user = await userManager.FindByEmailAsync(email);
        if (user is null) return AuthenticationRequired();
        if (!await identityStore.VerifyAuthenticatorCodeAsync(user, request?.Code, cancellationToken))
            return Unauthorized(new { error = new { code = "invalid_mfa_code", message = "The authenticator code is incorrect or has expired." } });

        var disabled = await userManager.SetTwoFactorEnabledAsync(user, false);
        if (!disabled.Succeeded)
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = new { code = "mfa_update_failed", message = "The authenticator could not be disabled." } });
        await userManager.ResetAuthenticatorKeyAsync(user);
        return Ok(new { data = new { enabled = false } });
    }

    [HttpGet("system/matching-algorithms")]
    public IActionResult MatchingAlgorithms()
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        var activeId = matchingAlgorithms.ActiveAlgorithm.Id;
        return Ok(new
        {
            data = matchingAlgorithms.Algorithms.Select(algorithm => new
            {
                id = algorithm.Id,
                name = algorithm.Name,
                description = algorithm.Description,
                isDefault = algorithm.IsDefault,
                isActive = algorithm.Id == activeId,
            }),
            activeAlgorithmId = activeId,
        });
    }

    [HttpPut("system/matching-algorithms/active")]
    public IActionResult SetMatchingAlgorithm([FromBody] MatchingAlgorithmSelectionRequest? request)
    {
        if (PrivilegedAuthorizationError() is { } authorizationError) return authorizationError;
        var previousAlgorithmId = matchingAlgorithms.ActiveAlgorithm.Id;
        if (request is null || !matchingAlgorithms.TrySetActive(request.AlgorithmId))
            return BadRequest(new { error = new { code = "invalid_matching_algorithm", message = "Select an available matching algorithm." } });

        var activeAlgorithmId = matchingAlgorithms.ActiveAlgorithm.Id;
        logger.LogInformation(
            "Matching algorithm changed by {ActorId} from {PreviousAlgorithmId} to {ActiveAlgorithmId}",
            User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown",
            previousAlgorithmId,
            activeAlgorithmId);
        return Ok(new { data = new { activeAlgorithmId } });
    }

    private IActionResult? PrivilegedAuthorizationError()
    {
        if (User.Identity?.IsAuthenticated != true) return AuthenticationRequired();
        return DeveloperRolePolicy.IsPrivileged(User)
            && DeveloperSessionPolicy.HasActiveTemporaryAccess(User, DateTimeOffset.UtcNow)
            ? null
            : StatusCode(StatusCodes.Status403Forbidden, new { error = new { code = "forbidden", message = "Administrator or developer access is required." } });
    }

    private static bool IsStudentAccount(PalsAccountSummary account) =>
        !account.Roles.Any(role => role is "admin" or "developer");

    private async Task<PalsUser?> CurrentPalsResourceOwnerAsync(CancellationToken cancellationToken)
    {
        if (!CurrentIdentity(out var email, out _)) return null;
        var owner = await dataStore.FindUserAsync(email, cancellationToken);
        return owner is not null && owner.Role is "admin" or "developer" ? owner : null;
    }

    private bool CurrentIdentity(out string email, out string role)
    {
        email = User.FindFirstValue(ClaimTypes.Email) ?? User.Identity?.Name ?? string.Empty;
        role = User.FindFirstValue(ClaimTypes.Role) ?? string.Empty;
        return User.Identity?.IsAuthenticated == true
            && email.Length > 0
            && role.Length > 0
            && DeveloperSessionPolicy.HasActiveTemporaryAccess(User, DateTimeOffset.UtcNow);
    }

    private IActionResult AuthenticationRequired() =>
        Unauthorized(new { error = new { code = "authentication_required", message = "Developer sign-in is required." } });

    private static string BuildAuthenticatorUri(string email, string key)
    {
        var normalizedKey = key.Replace(" ", "", StringComparison.Ordinal);
        var label = Uri.EscapeDataString($"PALs:{email}");
        var issuer = Uri.EscapeDataString("PALs");
        return $"otpauth://totp/{label}?secret={Uri.EscapeDataString(normalizedKey)}&issuer={issuer}&digits=6&period=30";
    }

    public sealed record LoginRequest(string? Email, string? Password);
    public sealed record MfaCodeRequest(string? Code);
    public sealed record MatchingAlgorithmSelectionRequest(string? AlgorithmId);
    public sealed record SystemAnnouncementRequest(string? Title, string? Message, string? AudienceRole);
    public sealed record CreateMaintenanceNoticeRequest(
        string? Message,
        DateTimeOffset? MaintenanceAt,
        DateTimeOffset? ExpiresAt);
    public sealed record DeveloperResourceRequest(
        string? Title,
        string? Description,
        string? ResourceUrl,
        string? ResourceType,
        string? Visibility,
        string? Status);
    public sealed record DeveloperResourceUploadRequest(
        IFormFile? File,
        string? Title,
        string? Description,
        string? ResourceType,
        string? Visibility,
        string? Status);
    public sealed record DeveloperResourceStatusRequest(string? Status);
    public sealed record DeveloperResourceDeleteRequest(string? ConfirmationName);
    public sealed record DeveloperUserStatusRequest(string? AccountStatus);
    public sealed record DeveloperReportActionRequest(long ReportId);
}
