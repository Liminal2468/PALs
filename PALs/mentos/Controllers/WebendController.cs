using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mentos.Host.Webend;

namespace Mentos.Host.Controllers;

[Authorize]
public abstract class WebendController : ControllerBase
{
    private const string SessionCookie = PalsSessionAuthenticationHandler.SessionCookie;
    private const string PendingCookie = "pals_host_pending";
    private const string SchoolDomain = "@cubao.sti.edu.ph";
    protected readonly HostDbservClient dbserv;
    private readonly IWebHostEnvironment environment;

    protected WebendController(HostDbservClient dbserv, IWebHostEnvironment environment)
    {
        this.dbserv = dbserv;
        this.environment = environment;
    }

    [AllowAnonymous]
    [HttpGet("auth/options")]
    public IActionResult AuthenticationOptions() => Ok(new { providers = new[] { "local-school-account" }, schoolDomain = SchoolDomain, termsRequired = true });

    [AllowAnonymous]
    [EnableRateLimiting("authentication")]
    [HttpPost("auth/login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email?.Trim().ToLowerInvariant();
        var isDummyAddress = IsDummyAddress(email);
        if (!request.TermsAccepted && !isDummyAddress)
            return BadRequest(Error("terms_required", "Accept the PALs terms before signing in."));
        if (!IsSchoolEmail(email)) return Unauthorized(Error("account_not_recognized", "Use a recognized STI College Cubao school account."));
        var response = await dbserv.SendAsync(HttpMethod.Post, "/internal/v1/auth/login", email!, new { email, termsAccepted = request.TermsAccepted }, cancellationToken);
        if (IsSessionResponse(response))
            return SetSessionFromDbserv(response);
        if (IsPasswordRequired(response))
        {
            ClearPendingAttempt();
            return Ok(new { passwordRequired = true });
        }
        return SetPendingFromDbserv(response);
    }

    [HttpGet("session")]
    public Task<IActionResult> Session(CancellationToken cancellationToken) => ProxyAuthSession(cancellationToken);

    [AllowAnonymous]
    [EnableRateLimiting("authentication")]
    [HttpPost("auth/admin/login")]
    public async Task<IActionResult> AdminLogin([FromBody] AdminLoginRequest request, CancellationToken cancellationToken)
    {
        var response = await dbserv.SendAsync(HttpMethod.Post, "/internal/v1/auth/admin/login", request.Email ?? "", request, cancellationToken);
        return SetSessionFromDbserv(response);
    }

    [AllowAnonymous]
    [EnableRateLimiting("authentication")]
    [HttpPost("auth/password/login")]
    public async Task<IActionResult> StudentPasswordLogin([FromBody] StudentPasswordRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email?.Trim().ToLowerInvariant();
        if (!request.TermsAccepted)
            return BadRequest(Error("terms_required", "Accept the PALs terms before signing in."));
        if (!IsSchoolEmail(email) || string.IsNullOrEmpty(request.Password))
            return Unauthorized(Error("invalid_credentials", "The school email or password is incorrect."));

        var response = await dbserv.SendAsync(
            HttpMethod.Post,
            "/internal/v1/auth/password/login",
            email!,
            new { email, password = request.Password, termsAccepted = true },
            cancellationToken);
        if (IsSessionResponse(response))
            return SetSessionFromDbserv(response);
        return SetPendingFromDbserv(response);
    }

    [AllowAnonymous]
    [EnableRateLimiting("authentication")]
    [HttpPost("auth/resend")]
    public async Task<IActionResult> ResendVerification(CancellationToken cancellationToken)
    {
        var attemptId = PendingAttemptId;
        if (string.IsNullOrWhiteSpace(attemptId))
            return Unauthorized(Error("verification_attempt_missing", "Start sign-in before requesting another code."));

        var response = await dbserv.SendAsync(
            HttpMethod.Post,
            "/internal/v1/auth/resend",
            "",
            new { attemptId },
            cancellationToken);
        if ((int)response.StatusCode >= 400)
        {
            if (IsPendingAttemptExpired(response))
                ClearPendingAttempt();
            return DbservResponse(response);
        }
        return SetPendingFromDbserv(response);
    }

    [AllowAnonymous]
    [EnableRateLimiting("authentication")]
    [HttpPost("auth/password/reset")]
    public async Task<IActionResult> RequestPasswordReset([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var email = body.TryGetProperty("email", out var emailValue)
            && emailValue.ValueKind == JsonValueKind.String
                ? emailValue.GetString()?.Trim().ToLowerInvariant()
                : null;
        if (!IsSchoolEmail(email))
            return BadRequest(Error("invalid_email", "Enter a valid school email address."));

        var response = await dbserv.SendAsync(
            HttpMethod.Post,
            "/internal/v1/auth/password/reset",
            email!,
            new { email },
            cancellationToken);
        return DbservResponse(response);
    }

    [AllowAnonymous]
    [EnableRateLimiting("authentication")]
    [RequestSizeLimit(16_384)]
    [HttpPost("auth/password/reset/confirm")]
    public async Task<IActionResult> ConfirmPasswordReset([FromBody] JsonElement body, CancellationToken cancellationToken)
    {
        var key = body.TryGetProperty("shrededkey", out var keyValue)
            && keyValue.ValueKind == JsonValueKind.String
                ? keyValue.GetString()
                : null;
        var newPassword = body.TryGetProperty("newPassword", out var passwordValue)
            && passwordValue.ValueKind == JsonValueKind.String
                ? passwordValue.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrEmpty(newPassword))
            return BadRequest(Error("password_reset_fields_required", "The password change link and a new password are required."));

        var response = await dbserv.SendAsync(
            HttpMethod.Post,
            "/internal/v1/auth/password/reset/confirm",
            "",
            new { shrededkey = key, newPassword },
            cancellationToken);
        return DbservResponse(response);
    }

    [HttpPost("auth/password")]
    public Task<IActionResult> SetStudentPassword([FromBody] StudentPasswordRequest request, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, "/internal/v1/auth/password", new { request.Password }, cancellationToken);

    [EnableRateLimiting("authentication")]
    [RequestSizeLimit(16_384)]
    [HttpPost("account/password")]
    public Task<IActionResult> ChangeStudentPassword([FromBody] JsonElement body, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, "/internal/v1/account/password", body, cancellationToken);

    [HttpDelete("session")]
    [HttpPost("auth/logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (Request.Cookies.TryGetValue(SessionCookie, out var token))
            await dbserv.SendAsync(HttpMethod.Delete, "/internal/v1/auth/session", "", null, cancellationToken, token);
        Response.Cookies.Delete(SessionCookie, HostCookieOptions.Create(Request, environment));
        Response.Cookies.Delete(PendingCookie, HostCookieOptions.Create(Request, environment));
        return Ok(new { authenticated = false });
    }

    [HttpGet("me")]
    public Task<IActionResult> Me(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/me", null, cancellationToken);

    [HttpPatch("me")]
    public Task<IActionResult> UpdateMe([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Patch, "/internal/v1/me", body, cancellationToken);

    [HttpGet("users")]
    public Task<IActionResult> Users(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/users", null, cancellationToken);

    [HttpGet("pages")]
    public Task<IActionResult> Pages(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/pages", null, cancellationToken);

    [HttpPatch("pages/{id:long}")]
    public Task<IActionResult> UpdatePage(long id, [FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Patch, $"/internal/v1/pages/{id}", body, cancellationToken);

    [HttpGet("tutors")]
    public Task<IActionResult> Tutors(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/tutors", null, cancellationToken);

    [HttpGet("tutees")]
    public Task<IActionResult> Tutees(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/tutees", null, cancellationToken);

    [HttpGet("learning-requests")]
    public Task<IActionResult> LearningRequests(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/learning-requests", null, cancellationToken);

    [HttpPost("learning-requests")]
    public Task<IActionResult> CreateLearningRequest([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/learning-requests", body, cancellationToken);

    [HttpDelete("learning-requests/{id:long}")]
    public Task<IActionResult> DeleteLearningRequest(long id, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Delete, $"/internal/v1/learning-requests/{id}", null, cancellationToken);

    [HttpPost("learning-requests/{id:long}/disposition")]
    public Task<IActionResult> SetLearningRequestDisposition(long id, [FromBody] object body, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, $"/internal/v1/learning-requests/{id}/disposition", body, cancellationToken);

    [HttpGet("sessions")]
    public Task<IActionResult> Sessions(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/sessions", null, cancellationToken);

    [HttpPost("sessions")]
    public Task<IActionResult> CreateSession([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/sessions", body, cancellationToken);

    [HttpPatch("sessions/{id:long}")]
    public Task<IActionResult> UpdateSession(long id, [FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Patch, $"/internal/v1/sessions/{id}", body, cancellationToken);

    [HttpGet("notifications")]
    public Task<IActionResult> Notifications([FromQuery] int limit = 50, CancellationToken cancellationToken = default) =>
        ProxyForSession(HttpMethod.Get, $"/internal/v1/notifications?limit={limit}", null, cancellationToken);

    [HttpPatch("notifications/{id:long}/read")]
    public Task<IActionResult> MarkNotificationRead(long id, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Patch, $"/internal/v1/notifications/{id}/read", new { }, cancellationToken);

    [HttpPatch("sessions/{id:long}/schedule")]
    public Task<IActionResult> RescheduleSession(long id, [FromBody] object body, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Patch, $"/internal/v1/sessions/{id}/schedule", body, cancellationToken);

    [HttpGet("chat/conversations")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ChatConversations(CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, "/internal/v1/chat/conversations", null, cancellationToken);

    [HttpGet("chat/students")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ChatStudents([FromQuery] string? query, CancellationToken cancellationToken)
    {
        var path = string.IsNullOrWhiteSpace(query)
            ? "/internal/v1/chat/students"
            : $"/internal/v1/chat/students?query={Uri.EscapeDataString(query)}";
        return ProxyForSession(HttpMethod.Get, path, null, cancellationToken);
    }

    [HttpPost("chat/direct-conversations")]
    public Task<IActionResult> CreateDirectChatConversation(
        [FromBody] JsonElement body,
        CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, "/internal/v1/chat/direct-conversations", body, cancellationToken);

    [HttpGet("chat/announcements")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ChatAnnouncements(CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, "/internal/v1/chat/announcements", null, cancellationToken);

    [HttpGet("maintenance/notices")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> MaintenanceNotices(CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, "/internal/v1/maintenance/notices", null, cancellationToken);

    [HttpGet("chat/conversations/{id:long}/messages")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ChatMessages(
        long id,
        [FromQuery] long? beforeMessageId,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var query = $"?limit={limit}";
        if (beforeMessageId.HasValue)
            query += $"&beforeMessageId={beforeMessageId.Value}";
        return ProxyForSession(
            HttpMethod.Get,
            $"/internal/v1/chat/conversations/{id}/messages{query}",
            null,
            cancellationToken);
    }

    [HttpGet("users/{id:long}/profile")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ChatUserProfile(long id, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, $"/internal/v1/users/{id}/profile", null, cancellationToken);

    [HttpDelete("chat/messages/{messageId:long}")]
    public Task<IActionResult> HideChatMessage(long messageId, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Delete, $"/internal/v1/chat/messages/{messageId}", null, cancellationToken);

    [HttpGet("chat/conversations/{id:long}/typing")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ChatTyping(long id, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, $"/internal/v1/chat/conversations/{id}/typing", null, cancellationToken);

    [HttpPost("chat/conversations/{id:long}/typing")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> SetChatTyping(
        long id,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, $"/internal/v1/chat/conversations/{id}/typing", body, cancellationToken);

    [HttpPost("chat/conversations/{id:long}/messages")]
    [RequestSizeLimit(16_384)]
    public Task<IActionResult> CreateChatMessage(
        long id,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, $"/internal/v1/chat/conversations/{id}/messages", body, cancellationToken);

    [HttpPost("chat/messages/{messageId:long}/reaction")]
    [EnableRateLimiting("chat-read")]
    public Task<IActionResult> ToggleChatMessageReaction(
        long messageId,
        [FromBody] JsonElement body,
        CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, $"/internal/v1/chat/messages/{messageId}/reaction", body, cancellationToken);

    [HttpPost("reports")]
    public Task<IActionResult> CreateUserReport(
        [FromBody] JsonElement body,
        CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, "/internal/v1/reports", body, cancellationToken);

    [HttpGet("dashboard")]
    public Task<IActionResult> Dashboard(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/dashboard", null, cancellationToken);

    [HttpGet("schedule")]
    public Task<IActionResult> Schedule([FromQuery] string? from, [FromQuery] string? to, CancellationToken cancellationToken)
    {
        var query = string.IsNullOrWhiteSpace(from) && string.IsNullOrWhiteSpace(to) ? "" : $"?from={Uri.EscapeDataString(from ?? "")}&to={Uri.EscapeDataString(to ?? "")}";
        return ProxyForSession(HttpMethod.Get, $"/internal/v1/schedule{query}", null, cancellationToken);
    }

    [HttpPost("schedule")]
    public Task<IActionResult> CreateSchedule([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/schedule", body, cancellationToken);

    [HttpPatch("schedule/{id:long}")]
    public Task<IActionResult> UpdateSchedule(long id, [FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Patch, $"/internal/v1/schedule/{id}", body, cancellationToken);

    [HttpDelete("schedule/{id:long}")]
    public Task<IActionResult> DeleteSchedule(long id, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Delete, $"/internal/v1/schedule/{id}", null, cancellationToken);

    [HttpGet("resources")]
    public Task<IActionResult> Resources(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/resources", null, cancellationToken);

    [HttpPost("resources")]
    public Task<IActionResult> CreateResource([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/resources", body, cancellationToken);

    [HttpPost("resources/upload")]
    [RequestSizeLimit(52_500_000)]
    public async Task<IActionResult> UploadResource(
        [FromForm] ResourceUploadRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TrySessionKey(out var sessionKey))
            return Unauthorized(Error("authentication_required", "Sign in before uploading a resource."));
        if (request?.File is null)
            return BadRequest(Error("resource_file_required", "Choose a file to upload."));

        var fields = new Dictionary<string, string>
        {
            ["Title"] = request.Title ?? "",
            ["Description"] = request.Description ?? "",
            ["ResourceType"] = request.ResourceType ?? "auto",
            ["Visibility"] = request.Visibility ?? "private",
            ["Status"] = request.Status ?? "active",
        };
        var response = await dbserv.SendMultipartAsync(
            HttpMethod.Post,
            "/internal/v1/resources/upload",
            request.File,
            fields,
            cancellationToken,
            sessionKey);
        return DbservResponse(response);
    }

    [HttpPatch("resources/{id:long}")]
    public Task<IActionResult> UpdateResource(long id, [FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Patch, $"/internal/v1/resources/{id}", body, cancellationToken);

    [HttpDelete("resources/{id:long}")]
    public Task<IActionResult> DeleteResource(long id, [FromBody] JsonElement body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Delete, $"/internal/v1/resources/{id}", body, cancellationToken);

    [HttpPatch("resources/{id:long}/status")]
    public Task<IActionResult> UpdateResourceStatus(long id, [FromBody] object body, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Patch, $"/internal/v1/resources/{id}/status", body, cancellationToken);

    [HttpGet("resources/{id:long}/file")]
    public async Task<IActionResult> DownloadResourceFile(long id, CancellationToken cancellationToken)
    {
        if (!TrySessionKey(out var sessionKey))
            return Unauthorized(Error("authentication_required", "Sign in before downloading a resource."));
        var response = await dbserv.SendFileAsync($"/internal/v1/resources/{id}/file", cancellationToken, sessionKey);
        if (response.Stream is null)
            return new ContentResult
            {
                StatusCode = (int)response.StatusCode,
                ContentType = response.ContentType,
                Content = response.ErrorContent,
            };

        HttpContext.Response.OnCompleted(() =>
        {
            response.Dispose();
            return Task.CompletedTask;
        });
        return File(response.Stream, response.ContentType, response.FileName ?? "resource");
    }

    [HttpPatch("resources/{id:long}/moderation")]
    public Task<IActionResult> ModerateResource(long id, [FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Patch, $"/internal/v1/resources/{id}/moderation", body, cancellationToken);

    [HttpGet("feedback")]
    public Task<IActionResult> Feedback(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/feedback", null, cancellationToken);

    [HttpPost("feedback")]
    public Task<IActionResult> CreateFeedback([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/feedback", body, cancellationToken);

    [HttpPost("feedback/{id:long}/votes")]
    public Task<IActionResult> Vote(long id, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, $"/internal/v1/feedback/{id}/votes", new { }, cancellationToken);

    [HttpPost("feedback/{id:long}/votes/down")]
    public Task<IActionResult> Downvote(long id, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, $"/internal/v1/feedback/{id}/votes/down", new { }, cancellationToken);

    [HttpPost("support")]
    public Task<IActionResult> Support([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/support", body, cancellationToken);

    [HttpGet("support/agents")]
    public Task<IActionResult> SupportAgents(CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, "/internal/v1/support/agents", null, cancellationToken);

    [HttpGet("support/tickets")]
    public Task<IActionResult> SupportTickets(CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, "/internal/v1/support/tickets", null, cancellationToken);

    [HttpGet("support/tickets/{id:long}")]
    public Task<IActionResult> SupportTicket(long id, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Get, $"/internal/v1/support/tickets/{id}", null, cancellationToken);

    [HttpPost("support/tickets/{id:long}/messages")]
    public Task<IActionResult> ReplyToSupportTicket(
        long id,
        [FromBody] object body,
        CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, $"/internal/v1/support/tickets/{id}/messages", body, cancellationToken);

    [HttpPost("analytics/events")]
    public Task<IActionResult> AnalyticsEvent([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/analytics/events", body, cancellationToken);

    [HttpPost("analytics/consent")]
    public Task<IActionResult> AnalyticsConsent([FromBody] object body, CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Post, "/internal/v1/analytics/consent", body, cancellationToken);

    [HttpGet("analytics/summary")]
    public Task<IActionResult> AnalyticsSummary(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/analytics/summary", null, cancellationToken);

    [HttpGet("analytics/consent")]
    public Task<IActionResult> AnalyticsConsentStatus(CancellationToken cancellationToken) => ProxyForSession(HttpMethod.Get, "/internal/v1/analytics/consent", null, cancellationToken);

    [HttpGet("connect/recommendations")]
    public Task<IActionResult> ConnectRecommendations(
        [FromQuery] long? requestId,
        [FromQuery] string? direction,
        CancellationToken cancellationToken)
    {
        var parameters = new List<string>();
        if (requestId.HasValue) parameters.Add($"requestId={requestId.Value}");
        if (!string.IsNullOrWhiteSpace(direction)) parameters.Add($"direction={Uri.EscapeDataString(direction)}");
        var query = parameters.Count == 0 ? "" : $"?{string.Join("&", parameters)}";
        return ProxyForSession(HttpMethod.Get, $"/internal/v1/connect/recommendations{query}", null, cancellationToken);
    }

    [HttpPost("connect")]
    public Task<IActionResult> Connect([FromBody] object body, CancellationToken cancellationToken) =>
        ProxyForSession(HttpMethod.Post, "/internal/v1/connect", body, cancellationToken);

    [HttpGet("rec-peer-tutor")]
    [HttpGet("recommended-peer-tutors")]
    [HttpGet("tutors/recommended")]
    public Task<IActionResult> RecommendedPeerTutors(CancellationToken cancellationToken) =>
        ConnectRecommendations(null, "tutors", cancellationToken);

    [HttpGet("rec-peer-tutee")]
    [HttpGet("tutees/recommended")]
    public Task<IActionResult> RecommendedPeerTutees(CancellationToken cancellationToken) =>
        ConnectRecommendations(null, "tutees", cancellationToken);

    [HttpGet("frontend/status")]
    public IActionResult Status() => Ok(new { status = "ready", service = "mentos-webend", configured = true });

    private async Task<IActionResult> ProxyForSession(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        if (!TrySessionKey(out var sessionKey)) return Unauthorized(Error("authentication_required", "Sign in before requesting this resource."));
        var response = await dbserv.SendAsync(method, path, "", body, cancellationToken, sessionKey);
        return DbservResponse(response);
    }

    private async Task<IActionResult> ProxyAuthSession(CancellationToken cancellationToken)
    {
        if (!TrySessionKey(out var sessionKey)) return Unauthorized(Error("authentication_required", "Sign in before opening PALs."));
        var response = await dbserv.SendAsync(HttpMethod.Get, "/internal/v1/auth/session", "", null, cancellationToken, sessionKey);
        return DbservResponse(response);
    }

    protected IActionResult SetSessionFromDbserv(DbservResponse response, bool clearPending = false)
    {
        if ((int)response.StatusCode >= 400) return DbservResponse(response);
        try
        {
            using var document = JsonDocument.Parse(response.Content);
            if (!document.RootElement.TryGetProperty("sessionKey", out var sessionKey)
                || sessionKey.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(sessionKey.GetString())
                || !document.RootElement.TryGetProperty("account", out var account))
                return StatusCode(StatusCodes.Status502BadGateway, Error("invalid_auth_response", "The authentication service returned an invalid session."));

            var trustedAdminSession =
                document.RootElement.TryGetProperty("trustedSession", out var trustedValue)
                && trustedValue.ValueKind == JsonValueKind.True
                && account.TryGetProperty("role", out var roleValue)
                && roleValue.ValueKind == JsonValueKind.String
                && roleValue.GetString() is "admin" or "developer";
            var maxAge = trustedAdminSession ? TimeSpan.FromDays(5) : TimeSpan.FromHours(8);
            Response.Cookies.Append(SessionCookie, sessionKey.GetString()!, HostCookieOptions.Create(Request, environment, maxAge));
            if (clearPending)
                Response.Cookies.Delete(PendingCookie, HostCookieOptions.Create(Request, environment));
            var passwordSetupRequired =
                document.RootElement.TryGetProperty("passwordSetupRequired", out var setupValue)
                && setupValue.ValueKind == JsonValueKind.True;
            var dummy =
                account.TryGetProperty("dummy", out var dummyValue)
                && dummyValue.ValueKind == JsonValueKind.True;
            var newAccountCreated =
                document.RootElement.TryGetProperty("newAccountCreated", out var newAccountValue)
                && newAccountValue.ValueKind == JsonValueKind.True;
            return Ok(new { authenticated = true, account = account.Clone(), passwordSetupRequired, dummy, newAccountCreated });
        }
        catch (JsonException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Error("invalid_auth_response", "The authentication service returned an invalid session."));
        }
    }

    private IActionResult SetPendingFromDbserv(DbservResponse response)
    {
        if ((int)response.StatusCode >= 400) return DbservResponse(response);
        try
        {
            using var document = JsonDocument.Parse(response.Content);
            if (!document.RootElement.TryGetProperty("attemptId", out var attemptId)
                || attemptId.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(attemptId.GetString())
                || !document.RootElement.TryGetProperty("expiresInSeconds", out var expires)
                || !expires.TryGetInt32(out var expiresInSeconds)
                || expiresInSeconds is <= 0 or > 600
                || !document.RootElement.TryGetProperty("codeLength", out var codeLengthValue)
                || !codeLengthValue.TryGetInt32(out var codeLength)
                || codeLength != 6)
                return StatusCode(StatusCodes.Status502BadGateway, Error("invalid_auth_response", "The authentication service returned an invalid verification attempt."));
            var deliveryMethod = document.RootElement.TryGetProperty("deliveryMethod", out var deliveryValue)
                && deliveryValue.ValueKind == JsonValueKind.String
                    ? deliveryValue.GetString()
                    : "email";
            if (deliveryMethod is not ("email" or "operator"))
                return StatusCode(StatusCodes.Status502BadGateway, Error("invalid_auth_response", "The authentication service returned an invalid verification method."));

            Response.Cookies.Append(
                PendingCookie,
                attemptId.GetString()!,
                HostCookieOptions.Create(Request, environment, TimeSpan.FromSeconds(expiresInSeconds)));
            return Ok(new { verificationRequired = true, expiresInSeconds, codeLength, deliveryMethod });
        }
        catch (JsonException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, Error("invalid_auth_response", "The authentication service returned an invalid verification attempt."));
        }
    }

    private static bool IsPasswordRequired(DbservResponse response)
    {
        if ((int)response.StatusCode >= 400) return false;
        try
        {
            using var document = JsonDocument.Parse(response.Content);
            return document.RootElement.TryGetProperty("passwordRequired", out var value)
                && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsSessionResponse(DbservResponse response)
    {
        if ((int)response.StatusCode >= 400) return false;
        try
        {
            using var document = JsonDocument.Parse(response.Content);
            return document.RootElement.TryGetProperty("sessionKey", out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    protected string? PendingAttemptId => Request.Cookies[PendingCookie];
    protected void ClearPendingAttempt() =>
        Response.Cookies.Delete(PendingCookie, HostCookieOptions.Create(Request, environment));

    protected bool IsPendingAttemptExpired(DbservResponse response) =>
        (int)response.StatusCode == StatusCodes.Status410Gone;

    protected static IActionResult DbservResponse(DbservResponse response) => new ContentResult { StatusCode = (int)response.StatusCode, ContentType = response.ContentType, Content = response.Content };
    protected bool TrySessionKey(out string sessionKey) { sessionKey = Request.Cookies[SessionCookie] ?? ""; return sessionKey.Length > 0; }
    private static bool IsSchoolEmail(string? email) => email is not null && email.EndsWith(SchoolDomain, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(email[..^SchoolDomain.Length], @"^[a-z]+(?:[-_][a-z]+)*\.[0-9]{6,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static bool IsDummyAddress(string? email) =>
        email is not null && email.StartsWith("dummy.", StringComparison.OrdinalIgnoreCase);
    private static object Error(string code, string message) => new { error = new { code, message } };
    public sealed record LoginRequest(string? Email, bool TermsAccepted);
    public sealed record StudentPasswordRequest(string? Email, string? Password, bool TermsAccepted = false);
    public sealed record AdminLoginRequest(string? Email, string? Password, string? MfaCode);
    public sealed record ResourceUploadRequest(
        IFormFile? File,
        string? Title,
        string? Description,
        string? ResourceType,
        string? Visibility,
        string? Status);
}
