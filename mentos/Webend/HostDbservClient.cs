using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Mentos.Host.Webend;

public sealed class HostDbservClient
{
    private readonly IHttpClientFactory clients;
    private readonly string sharedKey;

    public HostDbservClient(IHttpClientFactory clients, IConfiguration configuration)
    {
        this.clients = clients;
        sharedKey = configuration["HOST_SHARED_KEY"] ?? "";
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(sharedKey);

    public async Task<HttpResponseMessage> SendDeveloperRequestAsync(
        HttpRequest browserRequest,
        string path,
        string cookieHeader,
        CancellationToken cancellationToken,
        HttpMethod? methodOverride = null,
        bool includeQuery = true)
    {
        if (!IsConfigured) throw new InvalidOperationException("The HOST-to-DBSERV shared key is not configured.");

        using var request = new HttpRequestMessage(
            methodOverride ?? new HttpMethod(browserRequest.Method),
            includeQuery ? $"{path}{browserRequest.QueryString}" : path);
        request.Headers.Add("X-Pals-Host-Key", sharedKey);
        if (!string.IsNullOrWhiteSpace(cookieHeader))
            request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        var acceptHeaders = browserRequest.Headers["Accept"];
        if (acceptHeaders.Count > 0)
            request.Headers.TryAddWithoutValidation("Accept", acceptHeaders.ToArray());

        var hasBody = methodOverride is null
            && (browserRequest.ContentLength is > 0
                || browserRequest.Headers.ContainsKey("Transfer-Encoding"));
        if (hasBody)
        {
            request.Content = new StreamContent(browserRequest.Body);
            if (MediaTypeHeaderValue.TryParse(browserRequest.ContentType, out var contentType))
                request.Content.Headers.ContentType = contentType;
            if (browserRequest.ContentLength.HasValue)
                request.Content.Headers.ContentLength = browserRequest.ContentLength.Value;
        }

        var client = clients.CreateClient("dbserv");
        client.Timeout = TimeSpan.FromMinutes(3);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
    // Async   
    public async Task<DbservResponse> SendAsync(HttpMethod method, string path, string email, object? body, CancellationToken cancellationToken, string? sessionKey = null)
    {
        if (string.IsNullOrWhiteSpace(sharedKey))
            return new DbservResponse(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":\"dbserv_not_configured\",\"message\":\"The HOST-to-DBSERV shared key is not configured.\"}}", "application/json");

        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Pals-Host-Key", sharedKey);
        if (!string.IsNullOrWhiteSpace(email)) request.Headers.Add("X-Pals-User-Email", email);
        if (!string.IsNullOrWhiteSpace(sessionKey)) request.Headers.Add("X-Pals-Session", sessionKey);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await clients.CreateClient("dbserv").SendAsync(request, cancellationToken);
            return new DbservResponse(response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken), response.Content.Headers.ContentType?.ToString() ?? "application/json");
        }
        catch (HttpRequestException) { return new DbservResponse(HttpStatusCode.BadGateway, "{\"error\":{\"code\":\"dbserv_unreachable\",\"message\":\"The database service could not be reached.\"}}", "application/json"); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return new DbservResponse(HttpStatusCode.GatewayTimeout, "{\"error\":{\"code\":\"dbserv_timeout\",\"message\":\"The database service did not respond in time.\"}}", "application/json"); }
    }

    public async Task<DbservResponse> SendMultipartAsync(
        HttpMethod method,
        string path,
        IFormFile file,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken,
        string? sessionKey = null)
    {
        if (string.IsNullOrWhiteSpace(sharedKey))
            return new DbservResponse(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":\"dbserv_not_configured\",\"message\":\"The HOST-to-DBSERV shared key is not configured.\"}}", "application/json");

        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Pals-Host-Key", sharedKey);
        if (!string.IsNullOrWhiteSpace(sessionKey)) request.Headers.Add("X-Pals-Session", sessionKey);
        var content = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
            content.Add(new StringContent(value), name);
        content.Add(
            new StreamContent(file.OpenReadStream()),
            "File",
            Path.GetFileName(file.FileName.Replace('\\', '/')));
        request.Content = content;
        try
        {
            var client = clients.CreateClient("dbserv");
            client.Timeout = TimeSpan.FromMinutes(3);
            using var response = await client.SendAsync(request, cancellationToken);
            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            return new DbservResponse(response.StatusCode, responseContent, response.Content.Headers.ContentType?.ToString() ?? "application/json");
        }
        catch (HttpRequestException)
        {
            return new DbservResponse(HttpStatusCode.BadGateway, "{\"error\":{\"code\":\"dbserv_unreachable\",\"message\":\"The database service could not be reached.\"}}", "application/json");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new DbservResponse(HttpStatusCode.GatewayTimeout, "{\"error\":{\"code\":\"dbserv_timeout\",\"message\":\"The database service did not respond in time.\"}}", "application/json");
        }
    }

    public async Task<DbservFileResponse> SendFileAsync(
        string path,
        CancellationToken cancellationToken,
        string? sessionKey = null)
    {
        if (string.IsNullOrWhiteSpace(sharedKey))
            return DbservFileResponse.Error(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":\"dbserv_not_configured\",\"message\":\"The HOST-to-DBSERV shared key is not configured.\"}}");

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Pals-Host-Key", sharedKey);
        if (!string.IsNullOrWhiteSpace(sessionKey)) request.Headers.Add("X-Pals-Session", sessionKey);
        HttpResponseMessage? response = null;
        try
        {
            var client = clients.CreateClient("dbserv");
            client.Timeout = TimeSpan.FromMinutes(3);
            response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = response.StatusCode;
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
                response.Dispose();
                response = null;
                return DbservFileResponse.Error(statusCode, errorContent, contentType);
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var contentDisposition = response.Content.Headers.ContentDisposition;
            var fileName = contentDisposition?.FileNameStar ?? contentDisposition?.FileName;
            if (!string.IsNullOrWhiteSpace(fileName))
                fileName = Path.GetFileName(fileName.Trim('"').Replace('\\', '/'));
            var responseContentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            var ownedResponse = response;
            response = null;
            return new DbservFileResponse(ownedResponse.StatusCode, stream, responseContentType, fileName, null, ownedResponse);
        }
        catch (HttpRequestException)
        {
            return DbservFileResponse.Error(HttpStatusCode.BadGateway, "{\"error\":{\"code\":\"dbserv_unreachable\",\"message\":\"The database service could not be reached.\"}}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return DbservFileResponse.Error(HttpStatusCode.GatewayTimeout, "{\"error\":{\"code\":\"dbserv_timeout\",\"message\":\"The database service did not respond in time.\"}}");
        }
        finally
        {
            response?.Dispose();
        }
    }

    public static IActionResult ToActionResult(ControllerBase controller, DbservResponse response) =>
        new ContentResult { StatusCode = (int)response.StatusCode, ContentType = response.ContentType, Content = response.Content };
}

public sealed record DbservResponse(HttpStatusCode StatusCode, string Content, string ContentType);

public sealed class DbservFileResponse(
    HttpStatusCode statusCode,
    Stream? stream,
    string contentType,
    string? fileName,
    string? errorContent,
    HttpResponseMessage? response) : IDisposable
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public Stream? Stream { get; } = stream;
    public string ContentType { get; } = contentType;
    public string? FileName { get; } = fileName;
    public string? ErrorContent { get; } = errorContent;

    public static DbservFileResponse Error(
        HttpStatusCode statusCode,
        string content,
        string contentType = "application/json") =>
        new(statusCode, null, contentType, null, content, null);

    public void Dispose()
    {
        Stream?.Dispose();
        response?.Dispose();
    }
}
