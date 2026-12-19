/// <summary>
/// This is the admin route.
/// </summmary>
/// <ramarks>
/// This is the rerouted admin entry. In which, the old entry was on 
/// palsys.softshell-grue.ts.net which was served entirely on my tailnet.
/// This would fix the discrepancy on the admin login, allowing login as admin,
/// a few changes on the backend would be done by this week as of dec 7, 2026
/// 
/// - Rei
/// </remarks>
/// 
/// FIXME: route `/admin` still uses the old dev interface landing page.



using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;
using Mentos.Host.Webend;

namespace Mentos.Host.Controllers;

[ApiController]
public sealed class AdminProxyController(
    HostDbservClient dbserv,
    RequestTelemetryStore telemetry,
    ILogger<AdminProxyController> logger,
    IWebHostEnvironment environment) : Controller
{
    private static readonly HashSet<string> DeveloperLovesCookies =
        ["palsys_identity", "pals_mfa_pending"];
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    [HttpGet("/admin")]
    public Task<IActionResult> AdminRoot(CancellationToken cancellationToken) =>
        Request.Path.Value?.EndsWith("/", StringComparison.Ordinal) == true
            ? ProxyAsync("index.html", cancellationToken)
            : Task.FromResult<IActionResult>(Redirect("/admin/"));

    [HttpPost("/admin/dev/login")]
    [EnableRateLimiting("authentication")]
    public Task<IActionResult> DeveloperLogin(CancellationToken cancellationToken) =>
        ProxyAsync("dev/login", cancellationToken);

    [HttpPost("/admin/dev/mfa/verify")]
    [EnableRateLimiting("authentication")]
    public Task<IActionResult> VerifyMfa(CancellationToken cancellationToken) =>
        ProxyAsync("dev/mfa/verify", cancellationToken);

    [HttpPost("/admin/dev/mfa/setup")]
    [EnableRateLimiting("authentication")]
    public Task<IActionResult> SetupMfa(CancellationToken cancellationToken) =>
        ProxyAsync("dev/mfa/setup", cancellationToken);

    [HttpPost("/admin/dev/mfa/confirm")]
    [EnableRateLimiting("authentication")]
    public Task<IActionResult> ConfirmMfa(CancellationToken cancellationToken) =>
        ProxyAsync("dev/mfa/confirm", cancellationToken);

    [HttpGet("/admin/api/requests")]
    public Task<IActionResult> Requests(CancellationToken cancellationToken) =>
        ProxyAsync("dev/requests", cancellationToken);

    [HttpGet("/admin/api/notifications")]
    public Task<IActionResult> Notifications(CancellationToken cancellationToken) =>
        ProxyAsync("dev/notifications", cancellationToken);

    [HttpPatch("/admin/api/notifications/{id:long}/read")]
    public Task<IActionResult> MarkNotificationRead(long id, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/notifications/{id}/read", cancellationToken);

    [HttpGet("/admin/api/telemetry")]
    public async Task<IActionResult> Telemetry(CancellationToken cancellationToken)
    {
        var snapshot = telemetry.GetSnapshot();
        var sessionError = await RequireTrustedDeveloperSessionAsync(cancellationToken);
        if (sessionError is not null)
            return sessionError;

        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        return Ok(snapshot);
    }

    [HttpGet("/admin/api/reports")]
    public Task<IActionResult> Reports(CancellationToken cancellationToken) =>
        ProxyAsync("dev/reports", cancellationToken);

    [HttpPost("/admin/api/reports/{reportId:long}/check")]
    public Task<IActionResult> CheckReport(long reportId, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/reports/{reportId}/check", cancellationToken);

    [HttpGet("/admin/api/users/{userId:long}/profile")]
    public Task<IActionResult> UserProfile(long userId, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/users/{userId}/profile", cancellationToken);

    [HttpPost("/admin/api/users/{userId:long}/chat-mute")]
    [HttpDelete("/admin/api/users/{userId:long}/chat-mute")]
    public Task<IActionResult> ChatMute(long userId, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/users/{userId}/chat-mute", cancellationToken);

    [HttpPatch("/admin/api/users/{userId:long}/status")]
    public Task<IActionResult> UserStatus(long userId, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/users/{userId}/status", cancellationToken);

    [HttpGet("/admin/api/chat/moderation/logs")]
    public Task<IActionResult> ChatLogs(CancellationToken cancellationToken) =>
        ProxyAsync("dev/chat/moderation/logs", cancellationToken);

    [HttpGet("/admin/api/chat/moderation/archives")]
    public Task<IActionResult> ChatArchives(CancellationToken cancellationToken) =>
        ProxyAsync("dev/chat/moderation/archives", cancellationToken);

    [HttpGet("/admin/api/chat/moderation/calls")]
    public Task<IActionResult> ChatCalls(CancellationToken cancellationToken) =>
        ProxyAsync("dev/chat/moderation/calls", cancellationToken);

    [HttpGet("/admin/api/chat/moderation/violations")]
    public Task<IActionResult> ChatViolations(CancellationToken cancellationToken) =>
        ProxyAsync("dev/chat/moderation/violations", cancellationToken);

    [HttpGet("/admin/api/chat/announcements")]
    [HttpPost("/admin/api/chat/announcements")]
    public Task<IActionResult> ChatAnnouncements(CancellationToken cancellationToken) =>
        ProxyAsync("dev/chat/announcements", cancellationToken);

    [HttpGet("/admin/api/chat/maintenance")]
    [HttpPost("/admin/api/chat/maintenance")]
    public Task<IActionResult> ChatMaintenanceNotices(CancellationToken cancellationToken) =>
        ProxyAsync("dev/chat/maintenance", cancellationToken);

    [HttpGet("/admin/api/chat/maintenance/{id:long}")]
    public Task<IActionResult> ChatMaintenanceNotice(long id, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/chat/maintenance/{id}", cancellationToken);

    [HttpGet("/admin/api/support/tickets")]
    public Task<IActionResult> SupportTickets(CancellationToken cancellationToken) =>
        ProxyAsync("dev/support/tickets", cancellationToken);

    [HttpGet("/admin/api/support/tickets/{id:long}")]
    public Task<IActionResult> SupportTicket(long id, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/support/tickets/{id}", cancellationToken);

    [HttpPost("/admin/api/support/tickets/{id:long}/messages")]
    public Task<IActionResult> ReplyToSupportTicket(long id, CancellationToken cancellationToken) =>
        ProxyAsync($"dev/support/tickets/{id}/messages", cancellationToken);

    [AcceptVerbs("GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", Route = "/admin/{**path:minlength(1)}")]
    [RequestSizeLimit(52_500_000)]
    public async Task<IActionResult> Forward(string? path, CancellationToken cancellationToken)
        => await ProxyAsync(path, cancellationToken);

    private async Task<IActionResult> ProxyAsync(string? path, CancellationToken cancellationToken)
    {
        if (!TryMapPath(path, Request.Method, out var backendPath))
            return NotFound();
        if (!backendPath.StartsWith("/dev/", StringComparison.Ordinal)
            && backendPath != "/db/health")
        {
            return await ServeLocalInterfaceFileAsync(
                backendPath.TrimStart('/'),
                cancellationToken);
        }
        if (!dbserv.IsConfigured)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "admin_proxy_not_configured", message = "The developer interface proxy is not configured." },
            });

        HttpResponseMessage upstream;
        try
        {
            upstream = await dbserv.SendDeveloperRequestAsync(
                Request,
                backendPath,
                DeveloperCookieHeader(),
                cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Developer interface proxy could not reach DBSERV.");
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                error = new { code = "developer_interface_unavailable", message = "The developer interface is temporarily unavailable." },
            });
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Developer interface proxy timed out waiting for DBSERV.");
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                error = new { code = "developer_interface_timeout", message = "The developer interface did not respond in time." },
            });
        }

        using (upstream)
        {
            Response.StatusCode = (int)upstream.StatusCode;
            Response.Headers.CacheControl = "no-store";
            Response.Headers.Pragma = "no-cache";
            Response.Headers["X-Frame-Options"] = "DENY";

            if (upstream.Content.Headers.ContentType is { } contentType)
                Response.ContentType = contentType.ToString();
            if (upstream.Content.Headers.ContentLength is { } contentLength)
                Response.ContentLength = contentLength;
            if (upstream.Content.Headers.ContentDisposition is { } contentDisposition)
                Response.Headers[HeaderNames.ContentDisposition] = contentDisposition.ToString();

            if (upstream.Headers.TryGetValues(HeaderNames.SetCookie, out var setCookies))
            {
                foreach (var setCookie in setCookies)
                {
                    if (RewriteDeveloperCookie(setCookie) is { } rewritten)
                        Response.Headers.Append(HeaderNames.SetCookie, rewritten);
                }
            }

            if (!HttpMethods.IsHead(Request.Method))
                await upstream.Content.CopyToAsync(Response.Body, cancellationToken);
        }

        return new EmptyResult();
    }

    private async Task<IActionResult> ServeLocalInterfaceFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (IsDeveloperOnlyAsset(path))
        {
            var sessionError = await RequireTrustedDeveloperSessionAsync(cancellationToken);
            if (sessionError is not null)
                return sessionError;
        }

        if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            return View($"~/Views/Admin/{path[..^5]}.cshtml");

        var file = environment.ContentRootFileProvider.GetFileInfo($"admin/{path}");
        if (!file.Exists || file.IsDirectory)
            return NotFound();
        if (!ContentTypes.TryGetContentType(file.Name, out var contentType))
            contentType = "application/octet-stream";

        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
        Response.Headers["X-Frame-Options"] = "DENY";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.ContentType = contentType;
        if (HttpMethods.IsHead(Request.Method))
        {
            if (file.Length >= 0)
                Response.ContentLength = file.Length;
            return new EmptyResult();
        }

        return File(file.CreateReadStream(), contentType);
    }

    private async Task<IActionResult?> RequireTrustedDeveloperSessionAsync(
        CancellationToken cancellationToken)
    {
        if (!Request.Cookies.TryGetValue("palsys_identity", out var identityCookie)
            || string.IsNullOrWhiteSpace(identityCookie))
        {
            return Redirect("/admin/");
        }
        if (!dbserv.IsConfigured)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new { code = "admin_proxy_not_configured", message = "The developer session service is not configured." },
            });
        }

        HttpResponseMessage upstream;
        try
        {
            upstream = await dbserv.SendDeveloperRequestAsync(Request, "/dev/session", DeveloperCookieHeader(), cancellationToken, methodOverride: HttpMethod.Get, includeQuery: false);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Developer session check could not reach DBSERV.");
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                error = new { code = "developer_session_unavailable", message = "The developer session could not be verified." },
            });
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Developer session check timed out waiting for DBSERV.");
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                error = new { code = "developer_session_timeout", message = "The developer session check timed out." },
            });
        }

        using (upstream)
        {
            // dev login flow
            if (upstream.StatusCode == HttpStatusCode.Unauthorized)
            {
                Response.Cookies.Delete("palsys_identity", HostCookieOptions.Create(Request, environment));
                Response.Cookies.Delete("pals_mfa_pending", HostCookieOptions.Create(Request, environment));
                return Redirect("/admin/");
            }

            if (upstream.StatusCode == HttpStatusCode.Forbidden) return Redirect("/admin/");
                
            if (!upstream.IsSuccessStatusCode)
            {
                logger.LogError("Developer session check returned HTTP {StatusCode}.", (int)upstream.StatusCode);
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    error = new { code = "developer_session_unavailable", message = "The developer session could not be verified." },
                });
            }

            try
            {
                await using var stream = await upstream.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("data", out var data)
                    || data.ValueKind != JsonValueKind.Object
                    || !data.TryGetProperty("status", out var status)
                    || status.ValueKind != JsonValueKind.String
                    || status.GetString() != "authenticated"
                    || !data.TryGetProperty("email", out var email)
                    || email.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(email.GetString())
                    || !data.TryGetProperty("role", out var role)
                    || role.ValueKind != JsonValueKind.String
                    || role.GetString() is not ("admin" or "developer")
                    || !data.TryGetProperty("isPrivileged", out var isPrivileged)
                    || isPrivileged.ValueKind != JsonValueKind.True)
                {
                    return Redirect("/admin/");
                }
            }
            catch (JsonException exception)
            {
                logger.LogError(exception, "Developer session check returned an invalid response."); return StatusCode(StatusCodes.Status502BadGateway, new { error = new { code = "developer_session_invalid", message = "The developer session response was invalid." } });
            }
        }

        return null;
    }

    private string DeveloperCookieHeader()
    {
        try
        {
            var cookies = DeveloperLovesCookies.Where(Request.Cookies.ContainsKey).Select(name => $"{name}={Request.Cookies[name]}").ToArray();
            if (cookies.Length == 0) { logger.LogInformation("Dev Found No Cookies"); return ""; }

            return string.Join("; ", cookies);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to Bake developer cookie header.");
            throw;
        }
    }
    //  This part identifies which files require admin to be accessed.
    private static bool IsDeveloperOnlyAsset(string path) =>
        path.Equals("pals.html", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("pages/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("components/telemetry/", StringComparison.OrdinalIgnoreCase)
        || path.Equals("scripts/pals.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("scripts/live.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("styles/pals.css", StringComparison.OrdinalIgnoreCase);

    private static bool TryMapPath(string? requestedPath, string method, out string backendPath)
    {
        var path = requestedPath?.Trim('/') ?? "";
        if (path.Length == 0)
            path = "index.html";

        if (path.Contains("..", StringComparison.Ordinal)
            || path.Contains('\\')
            || path.Contains('%')
            || path.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '/' or '.' or '-' or '_')))
        {
            backendPath = "";
            return false;
        }

        if (path.StartsWith("dev/", StringComparison.Ordinal))
        {
            backendPath = $"/{path}";
            return true;
        }

        if (path == "db/health")
        {
            if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
            {
                backendPath = "";
                return false;
            }

            backendPath = $"/{path}";
            return true;
        }

        var isAllowedStaticFile =
            path is "index.html" or "pals.html" or "contactsupport.html" or "faqs.html"
            || path.StartsWith("pages/", StringComparison.Ordinal) && path.EndsWith(".html", StringComparison.Ordinal)
            || path.StartsWith("components/telemetry/", StringComparison.Ordinal) && path.EndsWith(".html", StringComparison.Ordinal)
            || path.StartsWith("scripts/", StringComparison.Ordinal) && path.EndsWith(".js", StringComparison.Ordinal)
            || path.StartsWith("styles/", StringComparison.Ordinal) && path.EndsWith(".css", StringComparison.Ordinal)
            || path.StartsWith("z/", StringComparison.Ordinal)
                && (path.EndsWith(".png", StringComparison.Ordinal)
                    || path.EndsWith(".svg", StringComparison.Ordinal)
                    || path.EndsWith(".ico", StringComparison.Ordinal));

        if (!isAllowedStaticFile || (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)))
        {
            backendPath = "";
            return false;
        }

        backendPath = $"/{path}";
        return true;
    }

    private static string? RewriteDeveloperCookie(string header)
    {
        var parts = header.Split(';');
        var nameValue = parts[0].Trim();
        var separator = nameValue.IndexOf('=');
        if (separator <= 0 || !DeveloperLovesCookies.Contains(nameValue[..separator]))
            return null;

        var attributes = parts.Skip(1)
            .Select(attribute => attribute.Trim())
            .Where(attribute =>
            {
                var name = attribute.Split('=', 2)[0].Trim();
                return name.Length > 0
                    && !name.Equals("path", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("domain", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("secure", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("httponly", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("samesite", StringComparison.OrdinalIgnoreCase);
            });

        return string.Join("; ", new[] { nameValue }
            .Concat(attributes)
            .Append("Path=/admin")
            .Append("Secure")
            .Append("HttpOnly")
            .Append("SameSite=Lax"));
    }
}
