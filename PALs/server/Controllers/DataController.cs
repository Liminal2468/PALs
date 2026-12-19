using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Palsys.Server.Data;
using Palsys.Server.Identity;

namespace Palsys.Server.Controllers;

[ApiController]
[Route("internal/v1")]
public sealed class DataController : ControllerBase
{
    private static readonly HashSet<string> AllowedChatReactions =
        ["👍", "❤️", "😂", "😮", "😢", "🎉"];
    private static readonly HashSet<string> AllowedReportOffenses =
        ["harassment", "inappropriate_content", "spam", "threats", "privacy", "other"];

    private readonly PalsDataStore store;
    private readonly DeveloperIdentityStore identity;
    private readonly PendingLoginStore pendingLogins;
    private readonly Hashlocke hashlocke;
    private readonly TotpConfig totpConfig;
    private readonly VerificationEmailSender verificationEmailSender;
    private readonly MatchingAlgorithmRegistry matchingAlgorithms;
    private readonly ChatMessageSendQueue chatMessageSendQueue;
    private readonly ChatTypingRegistry chatTypingRegistry;
    private readonly ResourceFileStorage resourceFiles;
    private readonly ILogger<DataController> logger;
    private readonly string hostKey;
    private readonly bool dummyAccountEnabled;
    private const string TermsVersion = "pals-terms-v1";

    public DataController(
        PalsDataStore store,
        DeveloperIdentityStore identity,
        PendingLoginStore pendingLogins,
        Hashlocke hashlocke,
        TotpConfig totpConfig,
        VerificationEmailSender verificationEmailSender,
        MatchingAlgorithmRegistry matchingAlgorithms,
        ChatMessageSendQueue chatMessageSendQueue,
        ChatTypingRegistry chatTypingRegistry,
        ResourceFileStorage resourceFiles,
        IConfiguration configuration,
        ILogger<DataController> logger)
    {
        this.store = store;
        this.identity = identity;
        this.pendingLogins = pendingLogins;
        this.hashlocke = hashlocke;
        this.totpConfig = totpConfig;
        this.verificationEmailSender = verificationEmailSender;
        this.matchingAlgorithms = matchingAlgorithms;
        this.chatMessageSendQueue = chatMessageSendQueue;
        this.chatTypingRegistry = chatTypingRegistry;
        this.resourceFiles = resourceFiles;
        this.logger = logger;
        hostKey = configuration["HOST_SHARED_KEY"] ?? "";
        dummyAccountEnabled = configuration.GetValue("DUMMY_ACCOUNT", true);
    }

    [HttpPost("auth/login")]
    public async Task<IActionResult> Login([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var email = String(body, "email")?.Trim().ToLowerInvariant();
        var isPalsAdminAddress = DeveloperLoginRoutingPolicy.IsPalsAdminAddress(email);
        if (!DummyAccountRules.IsSchoolEmail(email) && !isPalsAdminAddress)
            return Unauthorized(Error("account_not_recognized", "The account format is not recognized."));
        if (isPalsAdminAddress)
            return Ok(new { adminLoginRequired = true });
        if (DummyAccountRules.HasDummyPrefix(email))
        {
            if (!dummyAccountEnabled || !DummyAccountRules.IsDummyEmail(email))
                return Unauthorized(Error("account_not_recognized", "The account format is not recognized."));
            var dummy = await store.FindActiveDummyByEmailAsync(email!, cancellationToken);
            if (dummy is null)
                return Unauthorized(Error("account_not_recognized", "The account format is not recognized."));
            try
            {
                var sessionKey = await store.CreateDummySessionAsync(dummy, cancellationToken);
                return Ok(new
                {
                    sessionKey,
                    dummy = true,
                    passwordSetupRequired = false,
                    account = new
                    {
                        email = dummy.Email,
                        role = dummy.Role,
                        status = dummy.Status,
                        id = dummy.Id,
                        displayName = dummy.DisplayName,
                        schoolId = dummy.SchoolId,
                        dummy = true,
                    },
                });
            }
            catch (InvalidOperationException)
            {
                return Unauthorized(Error("account_not_recognized", "The account format is not recognized."));
            }
        }

        var accountStatus = await store.FindAccountStatusByEmailAsync(email!, cancellationToken);
        if (accountStatus is "suspended" or "disabled")
            return StatusCode(StatusCodes.Status403Forbidden, Error("account_unavailable", "This account cannot sign in. Contact PALs support if you believe this is a mistake."));

        var existingUser = await store.FindUserAsync(email!, cancellationToken);
        if (DeveloperLoginRoutingPolicy.RequiresAdminLogin(
                email,
                existingUser?.Role,
                existingUser?.IsDummy ?? false))
        {
            return Ok(new { adminLoginRequired = true });
        }

        var termsAccepted = body.TryGetProperty("termsAccepted", out var terms) && terms.ValueKind == JsonValueKind.True;
        if (!termsAccepted) return BadRequest(Error("terms_required", "Accept the PALs terms before signing in."));

        if (existingUser is not null
            && (existingUser.Role is "student" or "tutor" or "tutee")
            && await identity.HasStudentPasswordAsync(existingUser.Id, cancellationToken))
            return Ok(new { passwordRequired = true });

        return await SendVerificationCodeAsync(email!, termsAccepted, cancellationToken);
    }

    [HttpPost("auth/resend")]
    public async Task<IActionResult> ResendVerification([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var attemptId = String(body, "attemptId");
        var pending = string.IsNullOrWhiteSpace(attemptId) ? null : pendingLogins.Resend(attemptId);
        if (pending is null)
            return StatusCode(StatusCodes.Status410Gone, Error("verification_attempt_expired", "Start sign-in again to request a new code."));

        return await SendVerificationCodeAsync(pending, cancellationToken);
    }

    [HttpPost("auth/verify")]
    public async Task<IActionResult> VerifyLogin([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var attemptId = String(body, "attemptId");
        var code = String(body, "code");
        if (string.IsNullOrWhiteSpace(attemptId)
            || code is null
            || code.Length != totpConfig.CodeLength
            || !code.All(char.IsAsciiDigit))
            return BadRequest(Error("invalid_verification_code", $"Verification code must contain exactly {totpConfig.CodeLength} digits."));

        var verification = pendingLogins.Verify(attemptId, code);
        if (verification.Status != PendingLoginVerificationStatus.Verified)
        {
            var (statusCode, errorCode, message) = verification.Status switch
            {
                PendingLoginVerificationStatus.InvalidCode =>
                    (StatusCodes.Status400BadRequest, "invalid_verification_code", "The verification code is incorrect."),
                PendingLoginVerificationStatus.RecentlyUsed =>
                    (StatusCodes.Status409Conflict, "verification_code_recently_used", "This verification code was used recently. Request a new code or wait 30 seconds."),
                PendingLoginVerificationStatus.Expired =>
                    (StatusCodes.Status410Gone, "verification_attempt_expired", "The verification attempt has expired."),
                PendingLoginVerificationStatus.AttemptsExceeded =>
                    (StatusCodes.Status410Gone, "verification_attempts_exceeded", "Too many incorrect codes were entered."),
                _ =>
                    (StatusCodes.Status410Gone, "verification_attempt_not_found", "The verification attempt is no longer available."),
            };
            return StatusCode(statusCode, Error(errorCode, message));
        }

        if (verification.Email is null || !verification.TermsAccepted)
            return StatusCode(StatusCodes.Status502BadGateway, Error("invalid_login_attempt", "The verification attempt could not be completed."));

        var accountStatus = await store.FindAccountStatusByEmailAsync(verification.Email, cancellationToken);
        if (accountStatus is "suspended" or "disabled")
            return StatusCode(StatusCodes.Status403Forbidden, Error("account_unavailable", "This account cannot sign in. Contact PALs support if you believe this is a mistake."));

        var user = await store.FindUserAsync(verification.Email, cancellationToken);
        var newAccountCreated = user is null;
        if (newAccountCreated)
        {
            try
            {
                await store.ProvisionStudentAsync(verification.Email, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                return StatusCode(StatusCodes.Status409Conflict, Error("account_provisioning_conflict", "This account could not be provisioned. Contact PALs support."));
            }
            user = await store.FindUserAsync(verification.Email, cancellationToken);
        }
        if (user is null) return Unauthorized(Error("account_not_recognized", "The account is not active."));
        await store.RecordTermsAcceptanceAsync(verification.Email, TermsVersion, cancellationToken);
        var sessionKey = await store.CreateSessionAsync(user, cancellationToken);
        var passwordSetupRequired = (user.Role is "student" or "tutor" or "tutee")
            && !await identity.HasStudentPasswordAsync(user.Id, cancellationToken);
        return Ok(new
        {
            sessionKey,
            account = new { email = user.Email, role = user.Role, status = user.Status },
            newAccountCreated,
            passwordSetupRequired,
        });
    }

    [HttpPost("auth/password")]
    public async Task<IActionResult> SetStudentPassword([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (current.User!.Role is not ("student" or "tutor" or "tutee"))
            return Forbidden("Only student accounts can set a student password.");

        var password = String(body, "password");
        if (string.IsNullOrEmpty(password))
            return BadRequest(Error("password_required", "Enter a password."));

        var result = await identity.SetStudentPasswordAsync(current.User.Id, current.User.Email, password);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(error => error.Description));
            return BadRequest(Error("password_setup_failed", message));
        }

        return Ok(new { passwordSet = true });
    }

    [EnableRateLimiting("authentication")]
    [RequestSizeLimit(16_384)]
    [HttpPost("account/password")]
    public async Task<IActionResult> ChangeStudentPassword([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var user = current.User!;
        if (user.IsDummy || user.Role is not ("student" or "tutor" or "tutee"))
        {
            return Forbidden("Only PALs learner accounts can change a student password.");
        }

        var currentPassword = String(body, "currentPassword");
        var newPassword = String(body, "newPassword");
        if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword))
            return BadRequest(Error("password_required", "Enter your current password and a new password."));
        if (newPassword.Length is < 8 or > 128)
            return BadRequest(Error("invalid_new_password", "New passwords must contain 8 to 128 characters."));

        var result = await identity.ChangeStudentPasswordAsync(
            user.Id,
            user.Email,
            currentPassword,
            newPassword,
            cancellationToken);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(error => error.Description));
            return BadRequest(Error("password_change_failed", message));
        }

        return Ok(new { passwordChanged = true });
    }

    [HttpPost("auth/password/login")]
    public async Task<IActionResult> StudentPasswordLogin([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var email = String(body, "email")?.Trim().ToLowerInvariant();
        var password = String(body, "password");
        var termsAccepted = body.TryGetProperty("termsAccepted", out var terms) && terms.ValueKind == JsonValueKind.True;
        if (!termsAccepted)
            return BadRequest(Error("terms_required", "Accept the PALs terms before signing in."));
        if (!DummyAccountRules.IsSchoolEmail(email) || string.IsNullOrEmpty(password))
            return Unauthorized(Error("invalid_credentials", "The school email or password is incorrect."));
        if (ValidatorDeveloperAccessPolicy.IsAllowedEmail(email))
            return Unauthorized(Error("admin_login_required", "Use the developer sign-in for this validator account."));

        var user = await store.FindUserAsync(email!, cancellationToken);
        if (user is null
            || user.Role is not ("student" or "tutor" or "tutee")
            || await identity.AuthenticateStudentAsync(user.Id, email!, password, cancellationToken) is null)
        {
            return Unauthorized(Error("invalid_credentials", "The school email or password is incorrect."));
        }

        return await SendVerificationCodeAsync(email!, termsAccepted, cancellationToken);
    }

    [EnableRateLimiting("authentication")]
    [HttpPost("auth/password/reset")]
    public async Task<IActionResult> RequestPasswordReset([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var email = String(body, "email")?.Trim().ToLowerInvariant();
        if (!DummyAccountRules.IsSchoolEmail(email))
            return BadRequest(Error("invalid_email", "Enter a valid school email address."));

        // Keep delivery and storage failures indistinguishable from unknown accounts.
        try
        {
            await hashlocke.RequestChangeAsync(email!, cancellationToken);
        }
        catch (AmazonServiceException exception)
        {
            logger.LogError("Password reset email delivery failed with AWS error code {ErrorCode}.", exception.ErrorCode);
        }
        catch (AmazonClientException exception)
        {
            logger.LogError("Password reset email delivery failed with client error type {ErrorType}.", exception.GetType().Name);
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Password reset email delivery is not configured: {Message}", exception.Message);
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError("Password reset storage is unavailable; database error {ErrorNumber}.", exception.Number);
        }
        catch (DbUpdateException exception)
        {
            logger.LogError("Password reset identity storage is unavailable; error type {ErrorType}.", exception.GetType().Name);
        }

        return Ok(new
        {
            message = "If an account exists for this address, a password change link has been sent.",
        });
    }

    [EnableRateLimiting("authentication")]
    [RequestSizeLimit(16_384)]
    [HttpPost("auth/password/reset/confirm")]
    public async Task<IActionResult> ConfirmPasswordReset([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var key = String(body, "shrededkey");
        var password = String(body, "newPassword");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrEmpty(password))
            return BadRequest(Error("password_reset_fields_required", "The password change link and a new password are required."));
        if (password.Length is < 8 or > 128)
            return BadRequest(Error("invalid_new_password", "New passwords must contain 8 to 128 characters."));

        var result = await hashlocke.ChangePasswordAsync(key, password, cancellationToken);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(error => error.Description));
            return BadRequest(Error("password_reset_failed", message));
        }

        return Ok(new { passwordChanged = true });
    }

    private async Task<IActionResult> SendVerificationCodeAsync(
        string email,
        bool termsAccepted,
        CancellationToken cancellationToken)
    {
        var pending = pendingLogins.Create(email, termsAccepted);
        if (pending is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("verification_capacity_reached", "Sign-in is temporarily unavailable. Try again later."));

        return await SendVerificationCodeAsync(pending, cancellationToken);
    }

    private async Task<IActionResult> SendVerificationCodeAsync(
        PendingLoginStart pending,
        CancellationToken cancellationToken)
    {
        try
        {
            await verificationEmailSender.SendAsync(pending.Email, pending.Code, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            pendingLogins.Cancel(pending.AttemptId);
            throw;
        }
        catch (AmazonServiceException exception)
        {
            pendingLogins.Cancel(pending.AttemptId);
            logger.LogError("SES verification email delivery failed with AWS error code {ErrorCode}.", exception.ErrorCode);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("verification_delivery_failed", "The verification email could not be sent. Try again later."));
        }
        catch (AmazonClientException exception)
        {
            pendingLogins.Cancel(pending.AttemptId);
            logger.LogError("SES verification email delivery failed with client error type {ErrorType}.", exception.GetType().Name);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("verification_delivery_failed", "The verification email could not be sent. Try again later."));
        }
        catch (InvalidOperationException exception)
        {
            pendingLogins.Cancel(pending.AttemptId);
            logger.LogError("Verification email delivery configuration is invalid: {Message}", exception.Message);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("verification_delivery_unavailable", "Email verification is not configured."));
        }

        return Ok(new
        {
            attemptId = pending.AttemptId,
            expiresInSeconds = pending.ExpiresInSeconds,
            codeLength = pending.CodeLength,
            deliveryMethod = "email",
        });
    }

    [HttpPost("auth/admin/login")]
    public async Task<IActionResult> AdminLogin([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var email = String(body, "email");
        var password = String(body, "password");
        var credential = string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password)
            ? null
            : await identity.AuthenticateAsync(email, password, cancellationToken);
        if (credential is null || credential.Role is not ("admin" or "developer"))
            return Unauthorized(Error("invalid_credentials", "The administrator email or password is incorrect."));
        if (identity.RequiresMfa(credential) && !credential.TwoFactorEnabled)
            return StatusCode(StatusCodes.Status428PreconditionRequired, Error("mfa_setup_required", "Set up an authenticator app from the developer sign-in at /admin before signing in here."));
        if (credential.TwoFactorEnabled)
        {
            var code = String(body, "mfaCode");
            if (string.IsNullOrWhiteSpace(code))
                return Unauthorized(Error("mfa_required", "Enter the code from your authenticator app."));
            if (!await identity.VerifyAuthenticatorCodeAsync(credential.User, code, cancellationToken))
                return Unauthorized(Error("invalid_mfa_code", "The authenticator code is incorrect or has expired."));
        }
        var user = await store.FindUserAsync(credential.Email, cancellationToken);
        if (user is null) return Unauthorized(Error("invalid_credentials", "The administrator account is not active."));
        string sessionKey;
        try
        {
            sessionKey = await store.CreateTrustedAdminSessionAsync(
                user,
                cancellationToken,
                credential.TemporaryAccessExpiresAt);
        }
        catch (InvalidOperationException) when (credential.TemporaryAccessExpiresAt is not null)
        {
            return Unauthorized(Error("temporary_access_expired", "Developer access is unavailable or has expired."));
        }

        return Ok(new { sessionKey, trustedSession = true, account = new { email = user.Email, role = credential.Role, status = user.Status } });
    }

    [HttpGet("auth/session")]
    public async Task<IActionResult> AuthSession(CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var user = await SessionUser(cancellationToken);
        return user is null
            ? Unauthorized(Error("authentication_required", "Sign in before requesting the current session."))
            : Ok(new
            {
                authenticated = true,
                account = new
                {
                    email = user.Email,
                    role = user.Role,
                    status = user.Status,
                    id = user.Id,
                    displayName = user.DisplayName,
                    schoolId = user.SchoolId,
                    dummy = user.IsDummy,
                },
            });
    }

    [HttpDelete("auth/session")]
    public async Task<IActionResult> AuthLogout(CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var token = Request.Headers["X-Pals-Session"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(token)) await store.RevokeSessionAsync(token, cancellationToken);
        return Ok(new { authenticated = false });
    }

    [HttpPost("accounts/provision")]
    public async Task<IActionResult> Provision([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return Forbid();
        var email = String(body, "email");
        if (!DummyAccountRules.IsSchoolEmail(email)) return Unauthorized(Error("account_not_recognized", "The account format is not recognized."));
        var id = await store.ProvisionStudentAsync(email!, cancellationToken);
        return Ok(new { id, email = email!.ToLowerInvariant(), role = "student" });
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var user = current.User!;
        var account = await store.GetProfileAsync(user.Id, cancellationToken);
        if (account is null) return Unauthorized(Error("authentication_required", "The account is not active."));

        account["role"] = user.Role;
        return Ok(new { account });
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var rows = await store.QueryAsync("""
            SELECT
              (SELECT COUNT(DISTINCT ss.id) FROM study_sessions ss
               JOIN session_participants mine ON mine.study_session_id = ss.id
               WHERE mine.user_id = @user AND ss.session_status IN ('confirmed', 'completed')
                 AND ss.scheduled_start_utc >= DATE_FORMAT(UTC_TIMESTAMP(3), '%Y-%m-01')
                 AND ss.scheduled_start_utc < DATE_ADD(DATE_FORMAT(UTC_TIMESTAMP(3), '%Y-%m-01'), INTERVAL 1 MONTH)) AS sessions_this_month,
              (SELECT COALESCE(SUM(TIMESTAMPDIFF(MINUTE, ss.scheduled_start_utc, ss.scheduled_end_utc)) / 60, 0)
               FROM study_sessions ss JOIN session_participants mine ON mine.study_session_id = ss.id
               WHERE mine.user_id = @user AND ss.session_status = 'completed') AS hours_logged,
              (SELECT COUNT(DISTINCT peer.user_id) FROM study_sessions ss
               JOIN session_participants mine ON mine.study_session_id = ss.id AND mine.user_id = @user
               JOIN session_participants peer ON peer.study_session_id = ss.id AND peer.user_id <> @user
               WHERE ss.session_status IN ('confirmed', 'completed')) AS tutor_connections,
              (SELECT COUNT(*) FROM learning_requests WHERE tutee_user_id = @user AND request_status = 'open') AS open_requests
            """, cancellationToken, ("@user", current.User!.Id));
        return Ok(rows.SingleOrDefault() ?? new Dictionary<string, object?>());
    }

    [HttpPatch("me")]
    public async Task<IActionResult> UpdateMe([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (body.TryGetProperty("roles", out _))
            return BadRequest(Error("profile_roles_immutable", "Tutor and tutee roles are fixed when your profile is completed."));

        var firstName = String(body, "firstName")?.Trim();
        var lastName = String(body, "lastName")?.Trim();
        var middleInitial = String(body, "middleInitial")?.Trim();
        var displayName = String(body, "displayName")?.Trim();
        if (firstName is not null && !IsValidProfileName(firstName))
            return BadRequest(Error("invalid_first_name", "Enter a valid first name."));
        if (lastName is not null && !IsValidProfileName(lastName))
            return BadRequest(Error("invalid_last_name", "Enter a valid last name."));
        if (middleInitial is { Length: > 1 }
            || middleInitial is not null && middleInitial.Any(character => !char.IsLetter(character)))
            return BadRequest(Error("invalid_middle_initial", "Middle initial must be a single letter."));
        if (firstName is not null && lastName is not null)
            displayName = string.Join(" ", new[]
            {
                firstName,
                string.IsNullOrWhiteSpace(middleInitial) ? null : $"{middleInitial}.",
                lastName,
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (body.TryGetProperty("displayName", out _) && string.IsNullOrWhiteSpace(displayName))
            return BadRequest(Error("display_name_required", "A display name is required."));
        if (displayName?.Length > 120) return BadRequest(Error("display_name_too_long", "The display name is too long."));

        var gradeText = String(body, "grade")?.Trim();
        int? grade = null;
        if (body.TryGetProperty("grade", out _))
        {
            if (string.Equals(gradeText, "College", StringComparison.OrdinalIgnoreCase))
                grade = 13;
            else
            {
                gradeText = gradeText?.Replace("Grade ", "", StringComparison.OrdinalIgnoreCase);
                if (!int.TryParse(gradeText, out var parsedGrade) || parsedGrade is < 10 or > 12)
                    return BadRequest(Error("invalid_grade", "Choose Grade 10, Grade 11, Grade 12, or College."));
                grade = parsedGrade;
            }
        }

        var section = String(body, "section")?.Trim();
        if (section?.Length > 40) return BadRequest(Error("section_too_long", "The section is too long."));
        var bio = String(body, "bio");
        if (bio?.Length > 300) return BadRequest(Error("bio_too_long", "The bio is too long."));

        if (InvalidArray(body, "subjects"))
            return BadRequest(Error("invalid_profile_selection", "Interests must be an array."));
        var subjects = Strings(body, "subjects");
        if (subjects is not null && (subjects.Count > 20 || subjects.Any(subject => subject.Length is 0 or > 160)))
            return BadRequest(Error("invalid_subject_selection", "The subject selection is invalid."));

        var profile = await store.GetProfileAsync(current.User!.Id, cancellationToken);
        if (profile is null)
            return Unauthorized(Error("authentication_required", "The account is not active."));
        var completeOnboarding = profile.GetValueOrDefault("profile_complete") is false;
        if (completeOnboarding
            && (string.IsNullOrWhiteSpace(firstName)
                || string.IsNullOrWhiteSpace(lastName)
                || grade is null
                || string.IsNullOrWhiteSpace(section)
                || subjects is not { Count: > 0 }))
        {
            return BadRequest(Error("profile_fields_required", "Enter your first and last name, grade, section, and at least one learning interest to continue."));
        }

        try
        {
            await store.UpdateProfileAsync(
                current.User.Id,
                displayName,
                firstName,
                lastName,
                middleInitial,
                grade,
                section,
                bio,
                subjects,
                completeOnboarding,
                cancellationToken);
        }
        catch (ProfileRequirementsException exception)
        {
            return BadRequest(Error("profile_fields_required", exception.Message));
        }
        return await Me(cancellationToken);
    }

    private static bool IsValidProfileName(string value) =>
        value.Length is > 0 and <= 80
        && value.Any(char.IsLetter)
        && value.All(character =>
            char.IsLetter(character)
            || character is ' ' or '-' or '\'' or '’');

    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!Privileged(current.User!)) return Forbidden("Only administrators can list accounts.");
        var accounts = await store.ListAccountSummariesAsync(cancellationToken);
        return Ok(new { items = accounts.Select(AccountDto) });
    }

    [HttpPatch("users/{id:long}")]
    public async Task<IActionResult> UpdateUser(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!Privileged(current.User!)) return Forbidden("Only administrators can manage accounts.");

        var target = await store.FindAccountSummaryAsync(id, cancellationToken);
        if (target is null) return NotFound(Error("account_not_found", "The account was not found."));
        var status = String(body, "accountStatus") ?? String(body, "status");
        if (status is not null && status is not ("pending" or "active" or "suspended" or "disabled"))
            return BadRequest(Error("invalid_account_status", "The account status is invalid."));
        var roles = Strings(body, "roles");
        if (InvalidArray(body, "roles")) return BadRequest(Error("invalid_account_role", "Roles must be an array."));
        if (roles is not null && roles.Any(role => role is not ("tutor" or "tutee")))
            return BadRequest(Error("invalid_account_role", "Only tutor and tutee roles can be managed here."));
        if (status is null && roles is null)
            return BadRequest(Error("account_update_empty", "Provide an account status or roles to update."));
        if (target.Roles.Any(role => role is "admin" or "developer") && roles is not null)
            return Forbidden("Privileged roles cannot be changed through this account-management route.");

        var updated = await store.UpdateAccountAsync(current.User!.Id, id, status, roles, cancellationToken);
        return updated is null ? NotFound(Error("account_not_found", "The account was not found.")) : Ok(new { account = AccountDto(updated) });
    }

    [HttpGet("pages")]
    public async Task<IActionResult> Pages(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var pages = await store.ListPagesAsync(cancellationToken);
        if (!Privileged(current.User!))
        {
            var currentRole = current.User!.Role;
            pages = pages.Where(page =>
            {
                var enabled = page["isEnabled"] is true;
                var allowed = page["allowedRoles"] as string[] ?? [];
                return enabled && (allowed.Length == 0 || allowed.Contains(currentRole, StringComparer.OrdinalIgnoreCase));
            }).ToArray();
        }
        return Ok(new { items = pages });
    }

    [HttpPatch("pages/{id:long}")]
    public async Task<IActionResult> UpdatePage(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!Privileged(current.User!)) return Forbidden("Only administrators can manage page metadata.");
        var title = String(body, "title");
        if (title?.Length > 120) return BadRequest(Error("page_title_too_long", "The page title is too long."));
        var enabled = Boolean(body, "isEnabled", null);
        var showInNavigation = Boolean(body, "showInNavigation", null);
        var allowedRoles = Strings(body, "allowedRoles");
        if (InvalidArray(body, "allowedRoles")) return BadRequest(Error("invalid_page_roles", "Allowed roles must be an array."));
        if (allowedRoles is not null && allowedRoles.Any(role => role is not ("student" or "tutor" or "tutee" or "admin" or "developer")))
            return BadRequest(Error("invalid_page_roles", "The page role visibility is invalid."));
        if (title is null && enabled is null && showInNavigation is null && allowedRoles is null)
            return BadRequest(Error("page_update_empty", "Provide page metadata to update."));

        var page = await store.UpdatePageAsync(current.User!.Id, id, title, enabled, showInNavigation, allowedRoles, cancellationToken);
        return page is null ? NotFound(Error("page_not_found", "The page was not found.")) : Ok(new { page });
    }

    [HttpGet("tutors")]
    public async Task<IActionResult> Tutors(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var rows = await store.QueryAsync("""
            SELECT u.id, u.display_name, sp.grade_level, sp.strand,
                   GROUP_CONCAT(DISTINCT s.name ORDER BY s.name SEPARATOR ', ') AS subjects
            FROM users u JOIN user_roles ur ON ur.user_id = u.id JOIN roles r ON r.id = ur.role_id
            LEFT JOIN student_profiles sp ON sp.user_id = u.id
            JOIN tutor_subjects ts ON ts.tutor_user_id = u.id AND ts.verification_status = 'verified'
            JOIN subjects s ON s.id = ts.subject_id
            WHERE u.account_status = 'active' AND r.role_key = 'tutor'
            GROUP BY u.id, u.display_name, sp.grade_level, sp.strand ORDER BY u.display_name
            """, cancellationToken);
        return Ok(new { items = rows });
    }

    // TODO: notif - build the Mentos user notification UI over this feed.
    [HttpGet("notifications")]
    public async Task<IActionResult> Notifications(
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (limit is < 1 or > 100)
            return BadRequest(Error("invalid_notification_limit", "Notification limit must be between 1 and 100."));
        var feed = await store.ListUserNotificationsAsync(current.User!.Id, limit, cancellationToken);
        return Ok(new { items = feed.Items, unreadCount = feed.UnreadCount });
    }

    [HttpPatch("notifications/{id:long}/read")]
    public async Task<IActionResult> MarkNotificationRead(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (id <= 0)
            return BadRequest(Error("invalid_notification_id", "A valid notification ID is required."));
        if (!await store.MarkUserNotificationReadAsync(current.User!.Id, id, cancellationToken))
            return NotFound(Error("notification_not_found", "The notification was not found."));
        return Ok(new { id, read = true });
    }

    [HttpGet("tutees")]
    public async Task<IActionResult> Tutees(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(current.User!.Role))
            return Forbidden("Only student peer accounts can browse open learning requests.");
        var rows = await store.QueryAsync("""
            SELECT lr.id AS request_id, u.id AS user_id, u.display_name, sp.grade_level, sp.strand,
                   s.name AS subject, lr.requested_help, lr.current_proficiency, lr.created_at
            FROM learning_requests lr JOIN users u ON u.id = lr.tutee_user_id
            JOIN subjects s ON s.id = lr.subject_id LEFT JOIN student_profiles sp ON sp.user_id = u.id
            WHERE lr.request_status = 'open' AND u.account_status = 'active' AND u.id <> @user
            ORDER BY lr.created_at DESC
            """, cancellationToken, ("@user", current.User.Id));
        return Ok(new { items = rows });
    }

    [HttpGet("connect/recommendations")]
    public async Task<IActionResult> ConnectRecommendations(
        [FromQuery] long? requestId,
        [FromQuery] string? direction,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (requestId is <= 0) return BadRequest(Error("invalid_request_id", "The learning request ID must be positive."));
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(current.User!.Role))
            return Forbidden("Only student peer accounts can request matching recommendations.");
        var normalizedDirection = direction?.Trim().ToLowerInvariant();
        if (normalizedDirection is not null and not ("tutors" or "tutees"))
            return BadRequest(Error("invalid_match_direction", "Choose either tutors or tutees."));
        var isTutorPerspective = normalizedDirection switch
        {
            "tutors" => false,
            "tutees" => true,
            _ => current.User.Role == "tutor",
        };

        return Ok(new
        {
            algorithm = matchingAlgorithms.ActiveAlgorithm,
            direction = isTutorPerspective ? "tutees" : "tutors",
            items = await GetMatchingRecommendationsAsync(
                current.User,
                requestId,
                null,
                cancellationToken,
                isTutorPerspective),
        });
    }

    [HttpPost("connect")]
    public async Task<IActionResult> Connect([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var user = current.User!;
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(user.Role))
            return Forbidden("Only student peer accounts can request a connection.");

        var requestId = Long(body, "requestId");
        var candidateUserId = Long(body, "candidateUserId");
        var scheduledStart = ParseDate(String(body, "scheduledStartUtc"));
        var scheduledEnd = ParseDate(String(body, "scheduledEndUtc"));
        if (requestId is null or <= 0 || candidateUserId is null or <= 0)
            return BadRequest(Error("invalid_match", "A valid learning request and recommended user are required."));
        if (candidateUserId.Value == user.Id)
            return Conflict(Error("self_match_not_allowed", "You cannot connect with your own account."));
        if (scheduledStart is null || scheduledEnd is null || scheduledStart <= DateTime.UtcNow || scheduledEnd <= scheduledStart)
            return BadRequest(Error("invalid_session_time", "Choose a future start time and an end time after it."));

        var requestRows = await store.QueryAsync("""
            SELECT lr.tutee_user_id, lr.subject_id, lr.current_proficiency, lr.requested_help,
                   s.name AS subject, u.display_name, sp.grade_level, sp.strand
            FROM learning_requests lr
            JOIN users u ON u.id = lr.tutee_user_id AND u.account_status = 'active'
            JOIN subjects s ON s.id = lr.subject_id AND s.is_active = TRUE
            LEFT JOIN student_profiles sp ON sp.user_id = u.id
            WHERE lr.id = @request AND lr.request_status = 'open'
            """, cancellationToken, ("@request", requestId.Value));
        var request = requestRows.SingleOrDefault();
        if (request is null)
            return Conflict(Error("match_unavailable", "This learning request is no longer open."));
        var requestOwnerId = Convert.ToInt64(request["tutee_user_id"], System.Globalization.CultureInfo.InvariantCulture);
        var direction = PeerRequestAccessPolicy.GetConnectionDirection(user.Id, candidateUserId.Value, requestOwnerId);
        if (direction is null)
            return Conflict(Error("match_unavailable", "Choose the owner of the open request or an eligible tutor."));

        var algorithm = matchingAlgorithms.ActiveAlgorithm;
        MatchingRecommendation recommendation;
        long tuteeUserId;
        long tutorUserId;
        bool isTutor;
        if (direction == PeerConnectionDirection.RequestTutor)
        {
            var matchedTutor = (await GetMatchingRecommendationsAsync(
                user, requestId, candidateUserId, cancellationToken, isTutorPerspective: false)).SingleOrDefault();
            if (matchedTutor is null)
                return Conflict(Error("match_unavailable", "This tutor is no longer an eligible match for the learning request."));
            recommendation = matchedTutor;
            tuteeUserId = user.Id;
            tutorUserId = candidateUserId.Value;
            isTutor = false;
        }
        else
        {
            recommendation = new MatchingRecommendation(
                requestId.Value,
                requestOwnerId,
                Convert.ToString(request["display_name"]) ?? "",
                "tutee",
                Convert.ToString(request["subject"]) ?? "",
                OptionalString(request, "requested_help"),
                OptionalInt(request, "current_proficiency"),
                0,
                OptionalInt(request, "grade_level"),
                OptionalString(request, "strand"),
                "unverified",
                0,
                new Dictionary<string, double?>(),
                "Direct peer-support offer; not algorithm-ranked.");
            tuteeUserId = requestOwnerId;
            tutorUserId = user.Id;
            isTutor = true;
        }
        var subjectId = Convert.ToInt64(request["subject_id"], System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            var sessionId = await store.CreateConnectionSessionAsync(
                requestId.Value,
                tuteeUserId,
                tutorUserId,
                user.Id,
                subjectId,
                isTutor ? PeerRequestAccessPolicy.PeerOfferAlgorithmVersion : algorithm.Id,
                recommendation.Score,
                recommendation.ScoreComponents,
                recommendation.Explanation,
                scheduledStart.Value,
                scheduledEnd.Value,
                cancellationToken);
            return Ok(new { sessionId, requestId, status = "requested" });
        }
        catch (ConnectionRequestConflictException exception)
        {
            return Conflict(Error("connection_conflict", exception.Message));
        }
    }

    [HttpGet("learning-requests")]
    public async Task<IActionResult> LearningRequests(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var rows = await store.QueryAsync("""
            SELECT lr.id, s.name AS subject, lr.topic_id, lr.current_proficiency, lr.requested_help,
                   lr.preferred_format, lr.request_status, lr.created_at, lr.updated_at
            FROM learning_requests lr JOIN subjects s ON s.id = lr.subject_id
            WHERE lr.tutee_user_id = @id AND lr.request_status <> 'deleted'
            ORDER BY lr.created_at DESC
            """, cancellationToken, ("@id", current.User!.Id));
        return Ok(new { items = rows });
    }

    [HttpPost("learning-requests")]
    public async Task<IActionResult> CreateLearningRequest([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(current.User!.Role))
            return Forbidden("Only student peer accounts can create a learning request.");
        var subject = String(body, "subject");
        if (string.IsNullOrWhiteSpace(subject)) return BadRequest(Error("subject_required", "A subject is required."));
        var requestedHelp = String(body, "requestedHelp")?.Trim();
        var proficiency = Number(body, "currentProficiency");
        var preferredFormat = String(body, "preferredFormat") ?? "either";
        if (requestedHelp?.Length > 4000)
            return BadRequest(Error("requested_help_too_long", "The learning request details are too long."));
        if (proficiency is < 1 or > 5)
            return BadRequest(Error("invalid_proficiency", "Current proficiency must be between 1 and 5."));
        if (preferredFormat is not ("one_to_one" or "group" or "either"))
            return BadRequest(Error("invalid_preferred_format", "The preferred session format is invalid."));
        var subjectId = await SubjectId(subject!, cancellationToken);
        var requestId = await store.CreateLearningRequestAsync(
            current.User.Id, subjectId, proficiency, requestedHelp, preferredFormat, cancellationToken);
        return Ok(new { requestId, status = "created" });
    }

    [HttpDelete("learning-requests/{id:long}")]
    public async Task<IActionResult> DeleteLearningRequest(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(current.User!.Role))
            return Forbidden("Only student peer accounts can delete their learning requests.");
        try
        {
            if (!await store.DeleteLearningRequestAsync(current.User.Id, id, cancellationToken))
                return NotFound(Error("learning_request_not_found", "The learning request was not found."));
            return Ok(new { deleted = true, requestId = id });
        }
        catch (ConnectionRequestConflictException exception)
        {
            return Conflict(Error("learning_request_in_use", exception.Message));
        }
    }

    [HttpPost("learning-requests/{id:long}/disposition")]
    public async Task<IActionResult> SetLearningRequestDisposition(
        long id,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(current.User!.Role))
            return Forbidden("Only student peer accounts can manage their learning requests.");
        var disposition = String(body, "disposition");
        if (disposition is not ("archive" or "keep" or "delete"))
            return BadRequest(Error("invalid_request_disposition", "Choose archive, keep, or delete."));

        var result = await store.SetLearningRequestDispositionAsync(
            current.User.Id, id, disposition, cancellationToken);
        return result switch
        {
            LearningRequestDispositionResult.Updated =>
                Ok(new { requestId = id, status = disposition == "keep" ? "open" : disposition == "archive" ? "archived" : "deleted" }),
            LearningRequestDispositionResult.NotFound =>
                NotFound(Error("learning_request_not_found", "The learning request was not found.")),
            _ => Conflict(Error("learning_request_not_ready", "Accept a tutor's session request before changing this post.")),
        };
    }

    [HttpGet("sessions")]
    public async Task<IActionResult> Sessions(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var rows = await store.QueryAsync("""
            SELECT ss.id, s.name AS subject, ss.scheduled_start_utc, ss.scheduled_end_utc,
                   (SELECT c.id
                    FROM conversations c
                    WHERE c.study_session_id = ss.id AND c.archived_at IS NULL
                    LIMIT 1) AS conversation_id,
                   (SELECT mr.learning_request_id
                    FROM session_match_recommendations request_link
                    JOIN match_recommendations mr ON mr.id = request_link.match_recommendation_id
                    WHERE request_link.study_session_id = ss.id
                    LIMIT 1) AS learning_request_id,
                   (SELECT lr.request_status
                    FROM session_match_recommendations request_link
                    JOIN match_recommendations mr ON mr.id = request_link.match_recommendation_id
                    JOIN learning_requests lr ON lr.id = mr.learning_request_id
                    WHERE request_link.study_session_id = ss.id
                    LIMIT 1) AS learning_request_status,
                   ss.session_status, ss.created_by_user_id, ss.created_at,
                   mine.participant_role AS current_participant_role,
                   mine.participation_status AS current_participation_status,
                   MAX(CASE WHEN peer.user_id <> @id THEN peer_user.display_name END) AS peer_name,
                   MAX(CASE WHEN peer.user_id <> @id THEN peer.participant_role END) AS peer_role
            FROM study_sessions ss
            JOIN session_participants mine ON mine.study_session_id = ss.id AND mine.user_id = @id
            LEFT JOIN session_participants peer ON peer.study_session_id = ss.id
            LEFT JOIN users peer_user ON peer_user.id = peer.user_id
            JOIN subjects s ON s.id = ss.subject_id
            GROUP BY ss.id, s.name, ss.scheduled_start_utc, ss.scheduled_end_utc, ss.session_status,
                     ss.created_by_user_id, ss.created_at, mine.participant_role, mine.participation_status
            ORDER BY ss.scheduled_start_utc DESC
            """, cancellationToken, ("@id", current.User!.Id));
        foreach (var row in rows)
        {
            row["scheduled_start_utc"] = UtcDateTime(row["scheduled_start_utc"]);
            row["scheduled_end_utc"] = UtcDateTime(row["scheduled_end_utc"]);
            row["created_at"] = UtcDateTime(row["created_at"]);
        }
        return Ok(new { items = rows });
    }

    [HttpGet("chat/conversations")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ChatConversations(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        return Ok(new { items = await store.ListChatConversationsAsync(current.User!.Id, cancellationToken) });
    }

    [HttpGet("chat/students")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ChatStudents([FromQuery] string? query, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (current.User!.Role != "tutor")
            return Forbidden("Only tutors can search for students to message.");

        var normalizedQuery = query?.Trim();
        if (normalizedQuery is null || normalizedQuery.Length is < 2 or > 80)
            return BadRequest(Error("invalid_student_search", "Search with 2 to 80 characters."));
        return Ok(new
        {
            items = await store.SearchChatStudentsAsync(current.User.Id, normalizedQuery, cancellationToken),
        });
    }

    [HttpPost("chat/direct-conversations")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> CreateDirectChatConversation(
        [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (current.User!.Role != "tutor")
            return Forbidden("Only tutors can start direct student conversations.");

        var studentUserId = Long(body, "studentUserId");
        if (studentUserId is null or <= 0 || studentUserId == current.User.Id)
            return BadRequest(Error("invalid_student", "Choose a valid student account."));
        var conversationId = await store.GetOrCreateDirectChatConversationAsync(
            current.User.Id,
            studentUserId.Value,
            cancellationToken);
        return conversationId is null
            ? NotFound(Error("student_not_found", "The active student was not found or cannot be messaged."))
            : Ok(new { conversationId });
    }

    [HttpGet("chat/conversations/{id:long}/messages")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ChatMessages(
        long id,
        [FromQuery] long? beforeMessageId,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        if (id <= 0 || beforeMessageId is <= 0 || limit is < 1 or > 100)
            return BadRequest(Error("invalid_message_page", "Use a positive conversation ID, an optional positive message cursor, and a page size from 1 to 100."));
        if (!await store.CanAccessChatConversationAsync(id, current.User!.Id, cancellationToken))
            return NotFound(Error("conversation_not_found", "The conversation was not found or is not accessible to this account."));

        return Ok(new
        {
            items = await store.ListChatMessagesAsync(id, current.User!.Id, beforeMessageId, limit, cancellationToken),
        });
    }

    [HttpGet("users/{id:long}/profile")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ChatUserProfile(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat profiles are available to student, tutor, and tutee accounts.");
        if (id <= 0)
            return BadRequest(Error("invalid_user_id", "The user ID must be positive."));

        var profile = await store.GetPublicChatProfileAsync(id, cancellationToken);
        return profile is null
            ? NotFound(Error("user_not_found", "The active student profile was not found."))
            : Ok(new { profile });
    }

    [HttpDelete("chat/messages/{messageId:long}")]
    public async Task<IActionResult> HideChatMessage(long messageId, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        if (messageId <= 0)
            return BadRequest(Error("invalid_message_id", "A valid message ID is required."));
        if (!await store.HideChatMessageForUserAsync(messageId, current.User!.Id, cancellationToken))
            return NotFound(Error("message_not_found", "The message was not found or is not accessible to this account."));
        return Ok(new { messageId, hidden = true });
    }

    [HttpGet("chat/conversations/{id:long}/typing")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ChatTyping(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        if (id <= 0)
            return BadRequest(Error("invalid_conversation_id", "The conversation ID must be positive."));
        if (!await store.CanAccessChatConversationAsync(id, current.User!.Id, cancellationToken))
            return NotFound(Error("conversation_not_found", "The conversation was not found or is not accessible to this account."));

        return Ok(new { isTyping = chatTypingRegistry.HasOtherUserTyping(id, current.User.Id) });
    }

    [HttpPost("chat/conversations/{id:long}/typing")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> SetChatTyping(
        long id,
        [FromBody] ChatTypingRequest request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        if (id <= 0)
            return BadRequest(Error("invalid_conversation_id", "The conversation ID must be positive."));
        if (!await store.CanAccessChatConversationAsync(id, current.User!.Id, cancellationToken))
            return NotFound(Error("conversation_not_found", "The conversation was not found or is not accessible to this account."));

        chatTypingRegistry.SetTyping(id, current.User.Id, request.IsTyping);
        return Ok(new { status = "updated" });
    }

    [HttpGet("chat/announcements")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ChatAnnouncements(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");

        return Ok(new
        {
            items = await store.ListSystemAnnouncementsAsync(
                current.User!.Role,
                includeArchived: false,
                cancellationToken),
        });
    }

    [HttpGet("maintenance/notices")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> MaintenanceNotices(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;

        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            items = await store.ListMaintenanceNoticesAsync(activeOnly: true, limit: 5, cancellationToken),
        });
    }

    [HttpPost("chat/messages/{messageId:long}/reaction")]
    [EnableRateLimiting("chat-read")]
    public async Task<IActionResult> ToggleChatMessageReaction(
        long messageId,
        [FromBody] ChatReactionRequest? request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        if (messageId <= 0 || request?.Reaction is null || !AllowedChatReactions.Contains(request.Reaction))
            return BadRequest(Error("invalid_chat_reaction", "Select one of the available message reactions."));

        var changed = await store.ToggleChatMessageReactionAsync(
            messageId,
            current.User!.Id,
            request.Reaction,
            cancellationToken);
        return changed
            ? Ok(new { status = "updated" })
            : NotFound(Error("message_not_found", "The message was not found or is not accessible to this account."));
    }

    [HttpPost("chat/conversations/{id:long}/messages")]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> CreateChatMessage(
        long id,
        [FromBody] ChatMessageRequest request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Chat is available to student, tutor, and tutee accounts.");
        var queued = await chatMessageSendQueue.EnqueueAsync(
            current.User!.Id,
            async queuedCancellationToken =>
            {
                var mutedUntil = await store.GetActiveChatMuteUntilAsync(current.User.Id, queuedCancellationToken);
                if (mutedUntil is not null)
                    return StatusCode(StatusCodes.Status403Forbidden, Error(
                        "chat_muted",
                        $"Chat sending is muted until {mutedUntil.Value:yyyy-MM-dd HH:mm} UTC."));
                if (id <= 0)
                    return BadRequest(Error("invalid_conversation_id", "The conversation ID must be positive."));
                if (!Guid.TryParseExact(request.ClientMessageId, "D", out var clientMessageId))
                    return BadRequest(Error("invalid_client_message_id", "Provide a valid client message UUID."));
                if (!ChatMessageRules.TryNormalize(request.Message, out var message))
                    return BadRequest(Error("invalid_message", $"Messages must contain 1 to {ChatMessageRules.MaximumLength} characters and cannot contain control characters."));
                if (ChatMessageRules.ContainsBlockedContent(message))
                {
                    await store.RecordChatModerationViolationAsync(
                        current.User.Id,
                        id,
                        "blocked_language",
                        queuedCancellationToken);
                    logger.LogInformation(
                        "Blocked chat message under content rules for user {UserId} in conversation {ConversationId}.",
                        current.User.Id,
                        id);
                    return UnprocessableEntity(Error(
                        "message_blocked",
                        "This message contains language that is not allowed. Edit it and try again."));
                }

                var result = await store.SaveChatMessageAsync(
                    id, current.User.Id, clientMessageId, message, queuedCancellationToken);
                return result.Status switch
                {
                    ChatMessageWriteStatus.Created => StatusCode(StatusCodes.Status201Created, result.Message),
                    ChatMessageWriteStatus.Duplicate => Ok(result.Message),
                    ChatMessageWriteStatus.ClientMessageIdConflict =>
                        Conflict(Error("client_message_id_conflict", "This client message ID was already used for different content.")),
                    ChatMessageWriteStatus.ConversationClosed =>
                        Conflict(Error("conversation_closed", "Messages cannot be sent to a cancelled or no-show session.")),
                    _ => NotFound(Error("conversation_not_found", "The conversation was not found or is not accessible to this account.")),
                };
            },
            cancellationToken);
        if (!queued.Accepted)
        {
            Response.Headers["Retry-After"] = "1";
            return StatusCode(StatusCodes.Status429TooManyRequests, Error(
                "rate_limit_exceeded",
                "The chat send queue is full. Try again shortly."));
        }
        return queued.Result!;
    }

    [HttpPost("reports")]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> CreateUserReport(
        [FromBody] UserReportRequest? request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!ChatRoleAllowed(current.User!))
            return Forbidden("Only student, tutor, and tutee accounts can submit user reports.");

        var offenseCode = request?.OffenseCode?.Trim().ToLowerInvariant();
        var details = request?.Details?.Trim();
        if (request is null || request.ReportedUserId <= 0
            || offenseCode is null || !AllowedReportOffenses.Contains(offenseCode)
            || details?.Length > 1000
            || request.ConversationId is <= 0
            || request.MessageId is <= 0
            || (request.MessageId.HasValue && !request.ConversationId.HasValue))
            return BadRequest(Error("invalid_user_report", "Choose a report reason, provide a valid user, and keep details under 1,000 characters."));

        var result = await store.CreateUserReportAsync(
            current.User!.Id,
            request.ReportedUserId,
            request.ConversationId,
            request.MessageId,
            offenseCode,
            string.IsNullOrWhiteSpace(details) ? null : details,
            cancellationToken);
        return result.Status switch
        {
            UserReportCreateStatus.Created => StatusCode(StatusCodes.Status201Created, new { id = result.ReportId, status = "open" }),
            UserReportCreateStatus.TargetNotFound => NotFound(Error("report_target_not_found", "The reported user was not found or cannot be reported.")),
            UserReportCreateStatus.InvalidContext => BadRequest(Error("invalid_report_context", "The selected conversation or message is not available for this report.")),
            _ => StatusCode(StatusCodes.Status429TooManyRequests, Error("report_rate_limit_exceeded", "You have submitted several reports recently. Try again later.")),
        };
    }

    [HttpPost("sessions")]
    public Task<IActionResult> CreateSession([FromBody] JsonElement body, CancellationToken cancellationToken) =>
        Connect(body, cancellationToken);

    [HttpPatch("sessions/{id:long}")]
    public async Task<IActionResult> UpdateSession(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var status = String(body, "status");
        if (status is not ("confirmed" or "cancelled" or "completed" or "no_show"))
            return BadRequest(Error("invalid_session_status", "The session status is invalid."));
        var result = await store.UpdateConnectionSessionAsync(id, current.User!.Id, status, cancellationToken);
        return result switch
        {
            SessionStatusUpdateResult.Updated => Ok(new { status = "updated" }),
            SessionStatusUpdateResult.NotFound => NotFound(Error("session_not_found", "The session was not found or is not accessible to this account.")),
            SessionStatusUpdateResult.InviteeResponseRequired => Forbidden("Only the invited peer can confirm a requested session."),
            SessionStatusUpdateResult.LearningRequestAlreadyMatched =>
                Conflict(Error("learning_request_already_matched", "Another tutor has already been accepted for this learning request.")),
            SessionStatusUpdateResult.LearningRequestUnavailable =>
                Conflict(Error("learning_request_unavailable", "This learning request is no longer available for a session.")),
            _ => Conflict(Error("invalid_session_transition", "The session cannot move from its current status to the requested status.")),
        };
    }

    [HttpPatch("sessions/{id:long}/schedule")]
    public async Task<IActionResult> RescheduleSession(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var requestedStart = ParseDate(String(body, "scheduledStartUtc"));
        if (id <= 0 || requestedStart is null)
            return BadRequest(Error("invalid_session_schedule", "Provide a valid future scheduledStartUtc value."));

        var result = await store.RescheduleConnectionSessionAsync(
            id,
            current.User!.Id,
            requestedStart.Value,
            cancellationToken);
        return result switch
        {
            SessionRescheduleResult.Updated => Ok(new { status = "updated" }),
            SessionRescheduleResult.NotFound => NotFound(Error("session_not_found", "The session was not found or is not accessible to this account.")),
            _ => Conflict(Error(
                "session_reschedule_not_allowed",
                "This session is outside your rescheduling window or the requested time violates its schedule limits.")),
        };
    }

    [HttpGet("schedule")]
    public async Task<IActionResult> Schedule([FromQuery] string? from, [FromQuery] string? to, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var start = ParseDate(from) ?? DateTime.UtcNow.AddMonths(-1);
        var end = ParseDate(to) ?? DateTime.UtcNow.AddMonths(12);
        if (end < start) return BadRequest(Error("invalid_date_range", "The schedule end must be after the start."));
        var rows = await store.QueryAsync("""
            SELECT event_id, on_date, after_date, event_name, description, is_active
            FROM schedule_events
            WHERE is_active = TRUE AND on_date <= @to AND after_date >= @from
            ORDER BY on_date, event_id
            """, cancellationToken, ("@from", start), ("@to", end));
        return Ok(new { items = rows });
    }

    [HttpPost("schedule")]
    public async Task<IActionResult> CreateSchedule([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var onDate = ParseDate(String(body, "onDate"));
        var afterDate = ParseDate(String(body, "afterDate"));
        var name = String(body, "eventName");
        if (onDate is null || afterDate is null || string.IsNullOrWhiteSpace(name) || afterDate < onDate)
            return BadRequest(Error("invalid_schedule_event", "eventName, OnDate, and AfterDate are required; AfterDate must not precede OnDate."));
        var id = await store.ScalarAsync("INSERT INTO schedule_events (created_by_user_id, on_date, after_date, event_name, description, is_active) VALUES (@user, @on, @after, @name, @description, @active); SELECT LAST_INSERT_ID();", cancellationToken, ("@user", current.User!.Id), ("@on", onDate), ("@after", afterDate), ("@name", name.Trim()), ("@description", String(body, "description")), ("@active", Boolean(body, "isActive", true)));
        return Ok(new { eventId = id, status = "created" });
    }

    [HttpPatch("schedule/{id:long}")]
    public async Task<IActionResult> UpdateSchedule(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!Privileged(current.User!)) return Forbidden("Only administrators can modify schedule events.");
        var onDate = ParseDate(String(body, "onDate"));
        var afterDate = ParseDate(String(body, "afterDate"));
        var changed = await store.ExecuteAsync("UPDATE schedule_events SET on_date = COALESCE(@on, on_date), after_date = COALESCE(@after, after_date), event_name = COALESCE(@name, event_name), description = COALESCE(@description, description), is_active = COALESCE(@active, is_active) WHERE event_id = @id", cancellationToken, ("@on", onDate), ("@after", afterDate), ("@name", String(body, "eventName")), ("@description", String(body, "description")), ("@active", Boolean(body, "isActive", null)), ("@id", id));
        return changed == 0 ? NotFound(Error("schedule_event_not_found", "The schedule event was not found.")) : Ok(new { status = "updated" });
    }

    [HttpDelete("schedule/{id:long}")]
    public async Task<IActionResult> DeleteSchedule(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!Privileged(current.User!)) return Forbidden("Only administrators can delete schedule events.");
        var changed = await store.ExecuteAsync("UPDATE schedule_events SET is_active = FALSE WHERE event_id = @id", cancellationToken, ("@id", id));
        return changed == 0 ? NotFound(Error("schedule_event_not_found", "The schedule event was not found.")) : Ok(new { status = "deleted" });
    }

    [HttpGet("resources")]
    public async Task<IActionResult> Resources(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        return Ok(new
        {
            items = await store.QueryAsync("""
                SELECT id, owner_user_id, title, description, resource_type, resource_url,
                       visibility, moderation_status, status, original_file_name, content_type,
                       file_size_bytes, file_storage_key IS NOT NULL AS downloadable,
                       created_at, updated_at
                FROM resources
                WHERE (moderation_status = 'visible' AND visibility = 'community' AND status = 'active')
                   OR owner_user_id = @user
                ORDER BY created_at DESC, id DESC
                """, cancellationToken, ("@user", current.User!.Id)),
        });
    }

    [HttpPost("resources")]
    public async Task<IActionResult> CreateResource([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var title = String(body, "title");
        if (!ResourceMetadataRules.IsValidTitle(title))
            return BadRequest(Error("invalid_resource_title", "Use a resource name up to 180 characters with letters, numbers, spaces, #, dashes, or underscores."));
        var description = String(body, "description");
        if (description?.Length > 4000) return BadRequest(Error("description_too_long", "The resource description is too long."));
        var resourceUrl = String(body, "resourceUrl");
        if (!IsSafeResourceUrl(resourceUrl))
            return BadRequest(Error("invalid_resource_url", "The resource URL must be an absolute HTTP or HTTPS URL."));
        var resourceType = ResourceMetadataRules.NormalizeResourceType(String(body, "resourceType"), null, resourceUrl);
        var visibility = ResourceMetadataRules.NormalizeVisibility(String(body, "visibility") ?? "private");
        var status = String(body, "status") ?? "active";
        if (!ResourceMetadataRules.IsAllowedResourceType(resourceType) || visibility.Length == 0 || status is not ("active" or "archived"))
            return BadRequest(Error("invalid_resource_metadata", "The resource type or visibility is invalid."));
        var resourceId = await store.CreateResourceAsync(
            current.User!.Id,
            title!.Trim(),
            description,
            resourceType,
            resourceUrl,
            visibility,
            status,
            null,
            null,
            null,
            null,
            "Resource submitted for moderation.",
            cancellationToken);
        return Ok(new { id = resourceId, status = "created", moderation = "pending" });
    }

    [HttpPost("resources/upload")]
    [RequestSizeLimit(52_500_000)]
    public async Task<IActionResult> UploadResource(
        [FromForm] ResourceUploadRequest? request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (request is null) return BadRequest(Error("invalid_resource_file", "Provide a resource file and its details."));
        if (!ResourceMetadataRules.IsValidTitle(request.Title))
            return BadRequest(Error("invalid_resource_title", "Use a resource name up to 180 characters with letters, numbers, spaces, #, dashes, or underscores."));
        if (request.Description?.Length > 4000)
            return BadRequest(Error("description_too_long", "The resource description is too long."));
        if (!ResourceFileStorage.TryDescribe(request.File, out var descriptor, out var fileError))
            return BadRequest(Error("invalid_resource_file", fileError));

        var visibility = ResourceMetadataRules.NormalizeVisibility(request.Visibility ?? "private");
        var resourceStatus = request.Status ?? "active";
        var resourceType = ResourceMetadataRules.NormalizeResourceType(request.ResourceType, descriptor!.OriginalFileName, null);
        if (!ResourceMetadataRules.IsAllowedResourceType(resourceType)
            || visibility.Length == 0
            || resourceStatus is not ("active" or "archived"))
        {
            return BadRequest(Error("invalid_resource_metadata", "The resource type, visibility, or status is invalid."));
        }

        var storageKey = await resourceFiles.SaveAsync(request.File!, descriptor, cancellationToken);
        try
        {
            var resourceId = await store.CreateResourceAsync(
                current.User!.Id,
                request.Title!.Trim(),
                request.Description,
                resourceType,
                null,
                visibility,
                resourceStatus,
                storageKey,
                descriptor.OriginalFileName,
                descriptor.ContentType,
                request.File!.Length,
                "File resource submitted for moderation.",
                cancellationToken);
            return Ok(new { id = resourceId, status = "created", moderation = "pending" });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            resourceFiles.Delete(storageKey);
            logger.LogError(exception, "Resource file metadata creation failed for owner {OwnerId}", current.User!.Id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("resource_upload_unavailable", "The uploaded resource could not be saved."));
        }
    }

    [HttpPatch("resources/{id:long}")]
    public async Task<IActionResult> UpdateResource(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var title = String(body, "title");
        var description = String(body, "description");
        var resourceUrl = String(body, "resourceUrl");
        var resourceType = String(body, "resourceType");
        var visibility = String(body, "visibility");
        var resourceStatus = String(body, "status");
        if (title is not null && !ResourceMetadataRules.IsValidTitle(title)
            || description?.Length > 4000)
            return BadRequest(Error("resource_field_invalid", "The resource name or description is invalid."));
        if (resourceUrl is not null && !IsSafeResourceUrl(resourceUrl))
            return BadRequest(Error("invalid_resource_url", "The resource URL must be an absolute HTTP or HTTPS URL."));
        var normalizedVisibility = visibility is null ? null : ResourceMetadataRules.NormalizeVisibility(visibility);
        if (normalizedVisibility is ""
            || resourceType is not null && !ResourceMetadataRules.IsAllowedResourceType(resourceType)
            || resourceStatus is not null && resourceStatus is not ("active" or "archived"))
            return BadRequest(Error("invalid_resource_metadata", "The resource type or visibility is invalid."));
        if (resourceUrl is not null)
        {
            var resourceRows = await store.QueryAsync(
                "SELECT file_storage_key FROM resources WHERE id = @id AND owner_user_id = @user LIMIT 1",
                cancellationToken,
                ("@id", id),
                ("@user", current.User!.Id));
            if (resourceRows.Count == 0)
                return NotFound(Error("resource_not_found", "The resource was not found or is not owned by this account."));
            if (!string.IsNullOrWhiteSpace(Convert.ToString(resourceRows[0]["file_storage_key"])))
                return BadRequest(Error("resource_source_immutable", "Uploaded files cannot be replaced with a link."));
        }
        var changed = await store.ExecuteAsync("""
            UPDATE resources
            SET title = COALESCE(@title, title),
                description = COALESCE(@description, description),
                resource_url = COALESCE(@url, resource_url),
                resource_type = COALESCE(@type, resource_type),
                visibility = COALESCE(@visibility, visibility),
                status = COALESCE(@status, status),
                moderation_status = 'pending'
            WHERE id = @id AND owner_user_id = @user
            """, cancellationToken,
            ("@title", title?.Trim()),
            ("@description", description),
            ("@url", resourceUrl),
            ("@type", resourceType?.Trim().ToLowerInvariant()),
            ("@visibility", normalizedVisibility),
            ("@status", resourceStatus),
            ("@id", id),
            ("@user", current.User!.Id));
        if (changed == 0) return NotFound(Error("resource_not_found", "The resource was not found or is not owned by this account."));
        await store.ExecuteAsync("INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes) VALUES (@resource, @reviewer, 'updated', 'Owner updated the resource; moderation returned to pending.')", cancellationToken, ("@resource", id), ("@reviewer", current.User.Id));
        return Ok(new { status = "updated", moderation = "pending" });
    }

    [HttpDelete("resources/{id:long}")]
    public async Task<IActionResult> DeleteResource(
        long id,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var expectedTitle = String(body, "confirmationName");
        var removal = await store.RemoveResourceAsync(
            id,
            current.User!.Id,
            current.User.Id,
            expectedTitle,
            "Owner removed the resource.",
            cancellationToken);
        if (removal.Status == ResourceRemovalStatus.NotFound)
            return NotFound(Error("resource_not_found", "The resource was not found or is not owned by this account."));
        if (removal.Status == ResourceRemovalStatus.ConfirmationMismatch)
            return Conflict(Error("resource_name_confirmation_required", "Type the exact resource name to confirm deletion."));
        if (!string.IsNullOrWhiteSpace(removal.StorageKey))
        {
            try
            {
                resourceFiles.Delete(removal.StorageKey);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogError(exception, "Resource file cleanup failed for resource {ResourceId}", id);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("resource_delete_cleanup_failed", "The resource was hidden but its file could not be removed from storage."));
            }
        }
        return Ok(new { status = "deleted" });
    }

    [HttpPatch("resources/{id:long}/status")]
    public async Task<IActionResult> UpdateResourceStatus(
        long id,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var status = String(body, "status");
        if (status is not ("active" or "archived"))
            return BadRequest(Error("invalid_resource_status", "Choose active or archived status."));
        var changed = await store.ExecuteAsync(
            "UPDATE resources SET status = @status WHERE id = @id AND owner_user_id = @user",
            cancellationToken,
            ("@status", status),
            ("@id", id),
            ("@user", current.User!.Id));
        return changed == 0
            ? NotFound(Error("resource_not_found", "The resource was not found or is not owned by this account."))
            : Ok(new { status });
    }

    [HttpGet("resources/{id:long}/file")]
    public async Task<IActionResult> DownloadResourceFile(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var rows = await store.QueryAsync("""
            SELECT file_storage_key, original_file_name, content_type, owner_user_id,
                   visibility, moderation_status, status
            FROM resources
            WHERE id = @id
              AND (owner_user_id = @user
                   OR (visibility = 'community' AND moderation_status = 'visible' AND status = 'active'))
            LIMIT 1
            """, cancellationToken, ("@id", id), ("@user", current.User!.Id));
        if (rows.Count == 0 || string.IsNullOrWhiteSpace(Convert.ToString(rows[0]["file_storage_key"])))
            return NotFound(Error("resource_file_not_found", "The downloadable resource was not found."));
        try
        {
            return File(
                resourceFiles.OpenRead(Convert.ToString(rows[0]["file_storage_key"])!),
                Convert.ToString(rows[0]["content_type"]) ?? "application/octet-stream",
                Convert.ToString(rows[0]["original_file_name"]) ?? "resource");
        }
        catch (IOException exception)
        {
            logger.LogError(exception, "Resource file could not be opened for download: {ResourceId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("resource_file_unavailable", "The resource file is currently unavailable."));
        }
    }

    [HttpPatch("resources/{id:long}/moderation")]
    public async Task<IActionResult> ModerateResource(long id, [FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        if (!Privileged(current.User!)) return Forbidden("Only administrators can moderate resources.");
        var moderationStatus = String(body, "moderationStatus") ?? String(body, "status");
        if (moderationStatus is not ("visible" or "flagged" or "removed"))
            return BadRequest(Error("invalid_moderation_status", "The moderation status is invalid."));
        var changed = await store.ExecuteAsync("UPDATE resources SET moderation_status = @status WHERE id = @id", cancellationToken, ("@status", moderationStatus), ("@id", id));
        if (changed == 0) return NotFound(Error("resource_not_found", "The resource was not found."));
        var auditAction = moderationStatus switch { "visible" => "approved", "removed" => "removed", _ => "flagged" };
        await store.ExecuteAsync("INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes) VALUES (@resource, @reviewer, @action, @notes)", cancellationToken, ("@resource", id), ("@reviewer", current.User!.Id), ("@action", auditAction), ("@notes", $"Administrator set moderation status to {moderationStatus}."));
        return Ok(new { status = "updated", moderation = moderationStatus });
    }

    [HttpGet("feedback")]
    public async Task<IActionResult> Feedback(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        return Ok(new
        {
            items = await store.QueryAsync("""
                SELECT fp.id, fp.author_user_id, u.display_name AS author, fp.title, fp.category,
                       fp.description, fp.created_at,
                       COUNT(fv.voter_user_id) AS votes,
                       SUM(CASE WHEN fv.vote_type = 'up' THEN 1 ELSE 0 END) AS upvotes,
                       SUM(CASE WHEN fv.vote_type = 'down' THEN 1 ELSE 0 END) AS downvotes,
                       MAX(CASE WHEN fv.voter_user_id = @user THEN 1 ELSE 0 END) AS voted_by_current_user,
                       MAX(CASE WHEN fv.voter_user_id = @user THEN fv.vote_type ELSE NULL END) AS user_vote_type
                FROM feedback_posts fp
                JOIN users u ON u.id = fp.author_user_id
                LEFT JOIN feedback_votes fv ON fv.post_id = fp.id
                WHERE fp.moderation_status = 'visible'
                GROUP BY fp.id, fp.author_user_id, u.display_name, fp.title, fp.category, fp.description, fp.created_at
                ORDER BY fp.created_at DESC
                """, cancellationToken, ("@user", current.User!.Id))
        });
    }

    [HttpPost("feedback")]
    public async Task<IActionResult> CreateFeedback([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var title = String(body, "title")?.Trim();
        var category = String(body, "category")?.Trim() ?? "Other";
        var description = String(body, "description")?.Trim();
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(description)) return BadRequest(Error("feedback_fields_required", "A feedback title and description are required."));
        if (title.Length > 120 || category.Length > 80 || description.Length > 2000) return BadRequest(Error("feedback_field_too_long", "The feedback data is too long."));
        await store.ExecuteAsync("INSERT INTO feedback_posts (author_user_id, title, category, description) VALUES (@user, @title, @category, @description)", cancellationToken, ("@user", current.User!.Id), ("@title", title), ("@category", category), ("@description", description));
        return Ok(new { status = "created" });
    }

    [HttpPost("feedback/{id:long}/votes")]
    public async Task<IActionResult> Vote(long id, CancellationToken cancellationToken)
    {
        return await SaveFeedbackVoteAsync(id, "up", cancellationToken);
    }

    [HttpPost("feedback/{id:long}/votes/down")]
    public async Task<IActionResult> Downvote(long id, CancellationToken cancellationToken)
    {
        return await SaveFeedbackVoteAsync(id, "down", cancellationToken);
    }

    private async Task<IActionResult> SaveFeedbackVoteAsync(
        long id,
        string voteType,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        await store.ExecuteAsync(
            "INSERT INTO feedback_votes (post_id, voter_user_id, vote_type) VALUES (@post, @user, @type) ON DUPLICATE KEY UPDATE vote_type = @type",
            cancellationToken,
            ("@post", id),
            ("@user", current.User!.Id),
            ("@type", voteType));
        return Ok(new { status = "voted", voteType });
    }

    [HttpGet("support/agents")]
    public async Task<IActionResult> SupportAgents(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        try
        {
            return Ok(new { items = await store.ListSupportAgentsAsync(cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Support staff roster lookup failed");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("support_staff_unavailable", "Support staff are temporarily unavailable."));
        }
    }

    [HttpGet("support/tickets")]
    public async Task<IActionResult> SupportTickets(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        try
        {
            return Ok(new { items = await store.ListSupportTicketsAsync(current.User!.Id, cancellationToken) });
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Support ticket listing failed for user {UserId}", current.User!.Id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("support_tickets_unavailable", "Your support tickets are temporarily unavailable."));
        }
    }

    [HttpGet("support/tickets/{id:long}")]
    public async Task<IActionResult> SupportTicket(long id, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        try
        {
            var thread = await store.GetSupportTicketThreadAsync(id, current.User!.Id, cancellationToken);
            return thread is null
                ? NotFound(Error("support_ticket_not_found", "The support ticket was not found."))
                : Ok(thread);
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Support ticket thread lookup failed for ticket {TicketId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("support_ticket_unavailable", "The support conversation is temporarily unavailable."));
        }
    }

    [HttpPost("support")]
    public async Task<IActionResult> Support(
        [FromBody] CreateSupportTicketRequest? request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var category = request?.Category?.Trim();
        var subject = request?.Subject?.Trim();
        var message = request?.Message?.Trim();
        if (string.IsNullOrWhiteSpace(message))
            return BadRequest(Error("support_fields_required", "A support message is required."));
        category = string.IsNullOrWhiteSpace(category) ? "General support" : category;
        subject = string.IsNullOrWhiteSpace(subject) ? "Student support request" : subject;
        if (category.Length > 80 || subject.Length > 180 || message.Length > 4000)
            return BadRequest(Error("support_field_too_long", "The support request is too long."));

        try
        {
            var agents = await store.ListSupportAgentsAsync(cancellationToken);
            if (agents.Count == 0)
                return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("support_staff_unavailable", "No support staff are currently available."));
            var assignedStaff = request?.AssignedStaffUserId is { } staffId
                ? agents.FirstOrDefault(agent => agent.Id == staffId)
                : agents[Random.Shared.Next(agents.Count)];
            if (assignedStaff is null)
                return BadRequest(Error("invalid_support_staff", "Choose an available teacher or administrator."));

            var ticketId = await store.CreateSupportTicketAsync(
                current.User!.Id,
                category,
                subject,
                message,
                assignedStaff,
                cancellationToken);
            return CreatedAtAction(nameof(SupportTicket), new { id = ticketId }, new
            {
                ticketId,
                status = "received",
                assignedStaff,
            });
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Support ticket assignment changed during creation for user {UserId}", current.User!.Id);
            return Conflict(Error("support_staff_changed", "That staff member is no longer available. Refresh the list and try again."));
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Support ticket creation failed for user {UserId}", current.User!.Id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("support_ticket_create_unavailable", "Your support ticket could not be saved right now."));
        }
    }

    [HttpPost("support/tickets/{id:long}/messages")]
    public async Task<IActionResult> ReplyToSupportTicket(
        long id,
        [FromBody] CreateSupportTicketMessageRequest? request,
        CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var message = request?.Message?.Trim();
        if (string.IsNullOrWhiteSpace(message))
            return BadRequest(Error("support_message_required", "Enter a message before sending."));
        if (message.Length > 4000)
            return BadRequest(Error("support_message_too_long", "Messages must be 4000 characters or fewer."));

        try
        {
            var thread = await store.GetSupportTicketThreadAsync(id, current.User!.Id, cancellationToken);
            if (thread is null)
                return NotFound(Error("support_ticket_not_found", "The support ticket was not found."));
            if (thread.Ticket.TicketStatus is "resolved" or "closed")
                return Conflict(Error("support_ticket_closed", "This support ticket is closed."));
            var added = await store.AddSupportTicketMessageAsync(
                id,
                current.User.Id,
                message,
                isSupportStaff: false,
                cancellationToken);
            return added
                ? Ok(new { status = "sent" })
                : Conflict(Error("support_ticket_closed", "This support ticket can no longer receive messages."));
        }
        catch (MySqlConnector.MySqlException exception)
        {
            logger.LogError(exception, "Support ticket reply failed for ticket {TicketId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("support_reply_unavailable", "Your reply could not be sent right now."));
        }
    }

    [HttpGet("analytics/consent")]
    public async Task<IActionResult> AnalyticsConsentStatus(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var consented = Convert.ToInt32(await store.ScalarAsync("""
            SELECT COUNT(*)
            FROM research_participants rp
            JOIN research_consents rc ON rc.user_id = rp.user_id
            WHERE rp.user_id = @user
              AND rp.withdrawn_at IS NULL
              AND rc.consent_type = 'phase2_usage_analytics'
              AND rc.withdrawn_at IS NULL
            """, cancellationToken, ("@user", current.User!.Id))) > 0;
        return Ok(new { consented });
    }

    [HttpPost("analytics/events")]
    public async Task<IActionResult> AnalyticsEvent([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var eventType = String(body, "eventType") ?? "page_view";
        var featureKey = String(body, "featureKey") ?? "unknown";
        var duration = Number(body, "durationSeconds");
        var allowedEvents = new[] { "page_view", "feature_view", "interaction", "session_action", "resource_submit", "feedback_submit", "support_submit" };
        if (!allowedEvents.Contains(eventType, StringComparer.Ordinal) || featureKey.Length > 64 || duration is < 0 or > 86400)
            return BadRequest(Error("invalid_analytics_event", "The analytics event is not allowed or contains invalid values."));
        var participant = await store.ScalarAsync("""
            SELECT rp.participant_key
            FROM research_participants rp
            WHERE rp.user_id = @user AND rp.withdrawn_at IS NULL
              AND EXISTS (
                  SELECT 1 FROM research_consents rc
                  WHERE rc.user_id = rp.user_id
                    AND rc.consent_type = 'phase2_usage_analytics'
                    AND rc.withdrawn_at IS NULL
              )
            LIMIT 1
            """, cancellationToken, ("@user", current.User!.Id));
        if (participant is null) return StatusCode(403, Error("analytics_consent_required", "Research analytics requires active consent."));
        await store.ExecuteAsync("INSERT INTO analytics_events (participant_key, event_type, feature_key, duration_seconds) VALUES (@participant, @event, @feature, @duration)", cancellationToken, ("@participant", participant), ("@event", eventType), ("@feature", featureKey), ("@duration", duration));
        return Ok(new { status = "recorded" });
    }

    [HttpPost("analytics/consent")]
    public async Task<IActionResult> AnalyticsConsent([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        var version = String(body, "consentVersion") ?? "phase2-v1";
        if (version.Length > 64) return BadRequest(Error("invalid_consent_version", "The consent version is too long."));
        var consented = Boolean(body, "consented", true) ?? true;
        await store.SetAnalyticsConsentAsync(current.User!.Id, version, consented, cancellationToken);
        return Ok(new { consented, consentVersion = version });
    }

    [HttpGet("analytics/summary")]
    public async Task<IActionResult> AnalyticsSummary(CancellationToken cancellationToken)
    {
        var current = await CurrentUser(cancellationToken);
        if (current.Error is not null) return current.Error;
        return Ok(new
        {
            items = await store.QueryAsync("""
                SELECT ae.event_type, ae.feature_key, COUNT(*) AS events,
                       COALESCE(SUM(ae.duration_seconds), 0) AS duration_seconds
                FROM analytics_events ae
                JOIN research_participants rp
                  ON rp.participant_key = ae.participant_key
                 AND rp.user_id = @user
                 AND rp.withdrawn_at IS NULL
                WHERE EXISTS (
                    SELECT 1 FROM research_consents rc
                    WHERE rc.user_id = rp.user_id
                      AND rc.consent_type = 'phase2_usage_analytics'
                      AND rc.withdrawn_at IS NULL
                )
                GROUP BY ae.event_type, ae.feature_key
                ORDER BY events DESC
                """, cancellationToken, ("@user", current.User!.Id))
        });
    }

    private async Task<(PalsUser? User, IActionResult? Error)> CurrentUser(CancellationToken cancellationToken)
    {
        if (!TrustedHost()) return (null, Forbid());
        var user = await SessionUser(cancellationToken);
        return user is null ? (null, Unauthorized(Error("authentication_required", "The account is not active."))) : (user, null);
    }

    private async Task<PalsUser?> SessionUser(CancellationToken cancellationToken)
    {
        var session = Request.Headers["X-Pals-Session"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(session)) return null;
        return await store.FindSessionUserAsync(session, cancellationToken);
    }

    private bool TrustedHost()
    {
        var provided = Request.Headers["X-Pals-Host-Key"].FirstOrDefault();
        return !string.IsNullOrEmpty(hostKey) && !string.IsNullOrEmpty(provided) && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hostKey), Encoding.UTF8.GetBytes(provided));
    }

    private static bool Privileged(PalsUser user) =>
        !user.IsDummy && user.Role is ("admin" or "developer");
    private static IActionResult Forbidden(string message) => new ObjectResult(Error("forbidden", message)) { StatusCode = StatusCodes.Status403Forbidden };
    private static object Error(string code, string message) => new { error = new { code, message } };
    private static string? String(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static List<string>? Strings(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.Array) return [];
        return value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()?.Trim() ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
    private static bool InvalidArray(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Array;
    private static int? Number(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;
    private static long? Long(JsonElement body, string name) => body.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : null;
    private static int? OptionalInt(IReadOnlyDictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) && value is not null
            ? Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)
            : null;
    private static string? OptionalString(IReadOnlyDictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) ? Convert.ToString(value) : null;
    private static bool? Boolean(JsonElement body, string name, bool? fallback) => body.TryGetProperty(name, out var value) && (value.ValueKind is JsonValueKind.True or JsonValueKind.False) ? value.GetBoolean() : fallback;
    private static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var formats = new[]
        {
            "MM-dd-yy:HH-mm",
            "MM-dd-yy:HH-mm-",
            "yyyy-MM-ddTHH:mm",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            "O",
        };
        return DateTime.TryParseExact(value.Trim(), formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed) ? parsed : null;
    }
    private static DateTime UtcDateTime(object? value) =>
        DateTime.SpecifyKind(
            Convert.ToDateTime(value, System.Globalization.CultureInfo.InvariantCulture),
            DateTimeKind.Utc);
    private async Task<long> SubjectId(string name, CancellationToken cancellationToken)
    {
        await store.ExecuteAsync("INSERT INTO subjects (name, is_active) VALUES (@name, TRUE) ON DUPLICATE KEY UPDATE is_active = TRUE", cancellationToken, ("@name", name.Trim()));
        return Convert.ToInt64(await store.ScalarAsync("SELECT id FROM subjects WHERE name = @name LIMIT 1", cancellationToken, ("@name", name.Trim())));
    }

    private async Task<IReadOnlyList<MatchingRecommendation>> GetMatchingRecommendationsAsync(
        PalsUser user,
        long? requestId,
        long? candidateUserId,
        CancellationToken cancellationToken,
        bool? isTutorPerspective = null)
    {
        var isTutor = isTutorPerspective ?? user.Role == "tutor";
        if (!PeerRequestAccessPolicy.CanBrowseOpenRequests(user.Role))
            throw new InvalidOperationException("The account role cannot request matching recommendations.");

        var rows = await store.QueryAsync("""
            SELECT lr.id AS learning_request_id, lr.tutee_user_id, tutee.display_name AS tutee_display_name,
                   tutee_profile.grade_level AS tutee_grade, tutee_profile.strand AS tutee_strand,
                   lr.current_proficiency, lr.requested_help,
                   ts.tutor_user_id, tutor.display_name AS tutor_display_name,
                   tutor_profile.grade_level AS tutor_grade, tutor_profile.strand AS tutor_strand,
                   ts.proficiency_level AS tutor_proficiency, ts.verification_status AS tutor_verification_status,
                   s.name AS subject
            FROM learning_requests lr
            JOIN users tutee ON tutee.id = lr.tutee_user_id AND tutee.account_status = 'active'
            JOIN subjects s ON s.id = lr.subject_id AND s.is_active = TRUE
            JOIN tutor_subjects ts ON ts.subject_id = lr.subject_id AND ts.verification_status = 'verified'
            JOIN users tutor ON tutor.id = ts.tutor_user_id AND tutor.account_status = 'active'
            JOIN user_roles tutor_role ON tutor_role.user_id = tutor.id
            JOIN roles tutor_role_type ON tutor_role_type.id = tutor_role.role_id AND tutor_role_type.role_key = 'tutor'
            LEFT JOIN student_profiles tutee_profile ON tutee_profile.user_id = tutee.id
            LEFT JOIN student_profiles tutor_profile ON tutor_profile.user_id = tutor.id
            WHERE lr.request_status = 'open'
              AND lr.preferred_format IN ('one_to_one', 'either')
              AND ts.tutor_user_id <> lr.tutee_user_id
              AND (@is_tutor = TRUE AND ts.tutor_user_id = @user_id
                   OR @is_tutor = FALSE AND lr.tutee_user_id = @user_id)
              AND (@request_id IS NULL OR lr.id = @request_id)
              AND (@candidate_id IS NULL OR
                   (@is_tutor = TRUE AND lr.tutee_user_id = @candidate_id)
                   OR (@is_tutor = FALSE AND ts.tutor_user_id = @candidate_id))
              AND NOT EXISTS (
                  SELECT 1
                  FROM match_recommendations mr
                  JOIN session_match_recommendations smr ON smr.match_recommendation_id = mr.id
                  JOIN study_sessions ss ON ss.id = smr.study_session_id
                  WHERE mr.learning_request_id = lr.id
                    AND mr.tutor_user_id = ts.tutor_user_id
                    AND ss.session_status IN ('requested', 'confirmed')
              )
              AND NOT EXISTS (
                  SELECT 1
                  FROM match_recommendations declined
                  JOIN learning_requests declined_request
                    ON declined_request.id = declined.learning_request_id
                  WHERE declined_request.tutee_user_id = lr.tutee_user_id
                    AND declined.tutor_user_id = ts.tutor_user_id
                    AND declined.declined_until > UTC_TIMESTAMP(3)
              )
            ORDER BY lr.created_at DESC, tutor.display_name
            """, cancellationToken,
            ("@is_tutor", isTutor),
            ("@user_id", user.Id),
            ("@request_id", requestId),
            ("@candidate_id", candidateUserId));

        var algorithm = matchingAlgorithms.ActiveAlgorithm;
        var recommendations = new List<MatchingRecommendation>();
        foreach (var row in rows)
        {
            var pair = new MatchingPair(
                Convert.ToInt64(row["learning_request_id"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToInt64(row["tutee_user_id"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(row["tutee_display_name"]) ?? "",
                OptionalInt(row, "tutee_grade"),
                OptionalString(row, "tutee_strand"),
                OptionalInt(row, "current_proficiency"),
                OptionalString(row, "requested_help"),
                Convert.ToInt64(row["tutor_user_id"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(row["tutor_display_name"]) ?? "",
                OptionalInt(row, "tutor_grade"),
                OptionalString(row, "tutor_strand"),
                Convert.ToInt32(row["tutor_proficiency"], System.Globalization.CultureInfo.InvariantCulture),
                Convert.ToString(row["tutor_verification_status"]) ?? "",
                Convert.ToString(row["subject"]) ?? "");

            var score = MatchingScorer.Score(pair, algorithm.Id);
            if (score is null) continue;

            recommendations.Add(new MatchingRecommendation(
                pair.LearningRequestId,
                isTutor ? pair.TuteeUserId : pair.TutorUserId,
                isTutor ? pair.TuteeDisplayName : pair.TutorDisplayName,
                isTutor ? "tutee" : "tutor",
                pair.Subject,
                pair.RequestedHelp,
                pair.CurrentProficiency,
                pair.TutorProficiency,
                isTutor ? pair.TuteeGrade : pair.TutorGrade,
                isTutor ? pair.TuteeStrand : pair.TutorStrand,
                pair.TutorVerificationStatus,
                Math.Round(score.Value, 2),
                score.Components,
                score.Explanation));
        }

        return algorithm.Id == MatchingAlgorithmRegistry.NoAlgorithm
            ? recommendations
            : recommendations
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.CandidateName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
    }

    private static bool ChatRoleAllowed(PalsUser user) => user.Role is "student" or "tutor" or "tutee";
    private static bool IsSafeResourceUrl(string? value) => ResourceMetadataRules.IsSafeResourceUrl(value);
    private static object AccountDto(PalsAccountSummary account) => new { id = account.Id, email = account.Email, displayName = account.DisplayName, accountStatus = account.Status, role = account.Roles.FirstOrDefault() ?? "student", roles = account.Roles };

    public sealed record ChatMessageRequest(string? ClientMessageId, string? Message);
    public sealed record ChatTypingRequest(bool IsTyping);
    public sealed record ChatReactionRequest(string? Reaction);
    public sealed record UserReportRequest(
        long ReportedUserId,
        string? OffenseCode,
        string? Details,
        long? ConversationId,
        long? MessageId);
    public sealed record ResourceUploadRequest(
        IFormFile? File,
        string? Title,
        string? Description,
        string? ResourceType,
        string? Visibility,
        string? Status);
}
