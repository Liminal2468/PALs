using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Palsys.Server.Data;
using Palsys.Server.Identity;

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

    public DeveloperController(
        DeveloperIdentityStore identityStore,
        SignInManager<PalIdentityUser> signInManager,
        UserManager<PalIdentityUser> userManager,
        MatchingAlgorithmRegistry matchingAlgorithms,
        ILogger<DeveloperController> logger,
        PalsDataStore dataStore,
        ResourceFileStorage resourceFiles)
    {
        this.identityStore = identityStore;
        this.signInManager = signInManager;
        this.userManager = userManager;
        this.matchingAlgorithms = matchingAlgorithms;
        this.logger = logger;
        this.dataStore = dataStore;
        this.resourceFiles = resourceFiles;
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
        if (account is null) return Unauthorized(new { error = new { code = "invalid_credentials", message = "Developer email or password is incorrect." } });

        if (identityStore.RequiresMfa(account) && !account.TwoFactorEnabled)
            return StatusCode(StatusCodes.Status428PreconditionRequired, new { error = new { code = "mfa_setup_required", message = "Set up an authenticator app before signing in to this privileged account." } });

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
            var id = await dataStore.ScalarAsync("""
                INSERT INTO resources
                    (owner_user_id, title, description, resource_type, resource_url, visibility, status, moderation_status)
                VALUES (@owner, @title, @description, @type, @url, @visibility, @status, 'pending');
                SELECT LAST_INSERT_ID();
                """, cancellationToken,
                ("@owner", owner.Id),
                ("@title", request.Title!.Trim()),
                ("@description", request.Description),
                ("@type", type),
                ("@url", request.ResourceUrl),
                ("@visibility", visibility),
                ("@status", status));
            await dataStore.ExecuteAsync(
                "INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes) VALUES (@resource, @reviewer, 'created', 'Developer submitted resource for moderation.')",
                cancellationToken,
                ("@resource", id),
                ("@reviewer", owner.Id));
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
                var id = await dataStore.ScalarAsync("""
                    INSERT INTO resources
                        (owner_user_id, title, description, resource_type, resource_url, visibility, status,
                         moderation_status, file_storage_key, original_file_name, content_type, file_size_bytes)
                    VALUES (@owner, @title, @description, @type, NULL, @visibility, @status,
                            'pending', @storage_key, @file_name, @content_type, @file_size);
                    SELECT LAST_INSERT_ID();
                    """, cancellationToken,
                    ("@owner", owner.Id),
                    ("@title", request.Title!.Trim()),
                    ("@description", request.Description),
                    ("@type", type),
                    ("@visibility", visibility),
                    ("@status", status),
                    ("@storage_key", storageKey),
                    ("@file_name", descriptor.OriginalFileName),
                    ("@content_type", descriptor.ContentType),
                    ("@file_size", request.File!.Length));
                await dataStore.ExecuteAsync(
                    "INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes) VALUES (@resource, @reviewer, 'created', 'Developer uploaded resource for moderation.')",
                    cancellationToken,
                    ("@resource", id),
                    ("@reviewer", owner.Id));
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
            var rows = await dataStore.QueryAsync(
                "SELECT title, file_storage_key FROM resources WHERE id = @id LIMIT 1",
                cancellationToken,
                ("@id", id));
            if (rows.Count == 0)
                return NotFound(new { error = new { code = "resource_not_found", message = "The resource was not found." } });
            var title = Convert.ToString(rows[0]["title"]) ?? "";
            if (!string.Equals(request?.ConfirmationName?.Trim(), title, StringComparison.Ordinal))
                return Conflict(new { error = new { code = "resource_name_confirmation_required", message = "Type the exact resource name to confirm deletion." } });
            var storageKey = Convert.ToString(rows[0]["file_storage_key"]);
            await dataStore.ExecuteAsync("""
                UPDATE resources
                SET moderation_status = 'removed', status = 'archived',
                    file_storage_key = NULL, original_file_name = NULL, content_type = NULL, file_size_bytes = NULL
                WHERE id = @id
                """, cancellationToken, ("@id", id));
            if (!CurrentIdentity(out var email, out _)) return AuthenticationRequired();
            var actor = await CurrentPalsResourceOwnerAsync(cancellationToken);
            if (actor is null)
                return Conflict(new { error = new { code = "resource_actor_unavailable", message = "The signed-in developer is not linked to a PALs account." } });
            await dataStore.ExecuteAsync(
                "INSERT INTO resource_audits (resource_id, reviewer_user_id, audit_action, notes) VALUES (@resource, @reviewer, 'removed', 'Developer removed the resource.')",
                cancellationToken,
                ("@resource", id),
                ("@reviewer", actor.Id));
            if (!string.IsNullOrWhiteSpace(storageKey)) resourceFiles.Delete(storageKey);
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
        catch (IOException exception)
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

    [HttpGet("mfa")]
    public async Task<IActionResult> MfaStatus()
    {
        if (!CurrentIdentity(out var email, out var role)) return AuthenticationRequired();
        var user = await userManager.FindByEmailAsync(email);
        return user is null
            ? AuthenticationRequired()
            : Ok(new { data = new { email, role, enabled = user.TwoFactorEnabled, provider = "totp" } });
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

        return Ok(new
        {
            data = new
            {
                provider = "totp",
                issuer = "PALs",
                account = email,
                manualKey = key.Replace(" ", "", StringComparison.Ordinal),
                otpauthUri = BuildAuthenticatorUri(email, key),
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
        if (!await identityStore.VerifyAuthenticatorCodeAsync(user, request?.Code, cancellationToken, requireEnabled: false))
            return Unauthorized(new { error = new { code = "invalid_mfa_code", message = "The authenticator code is incorrect or has expired." } });

        var enabled = await userManager.SetTwoFactorEnabledAsync(user, true);
        if (!enabled.Succeeded)
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = new { code = "mfa_setup_failed", message = "The authenticator could not be enabled." } });

        var recoveryCodes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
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
        return User.Identity?.IsAuthenticated == true && email.Length > 0 && role.Length > 0;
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
}
