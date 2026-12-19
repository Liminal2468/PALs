using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mentos.Host.Webend;

namespace Mentos.Host.Controllers;

[AllowAnonymous]
[ApiController]
[Route("api/app")]
public sealed class AppUpdatesController(HostDbservClient dbserv) : ControllerBase
{
    [HttpGet("updates")]
    public async Task<IActionResult> Updates(
        [FromQuery] int currentVersionCode = 0,
        [FromQuery] bool download = false,
        CancellationToken cancellationToken = default)
    {
        var path =
            $"/api/app/updates?currentVersionCode={currentVersionCode}&download={download.ToString().ToLowerInvariant()}";
        var response = await dbserv.SendFileAsync(path, cancellationToken);
        if (response.Stream is null)
        {
            return new ContentResult
            {
                StatusCode = (int)response.StatusCode,
                ContentType = response.ContentType,
                Content = response.ErrorContent,
            };
        }

        HttpContext.Response.OnCompleted(() =>
        {
            response.Dispose();
            return Task.CompletedTask;
        });
        return response.FileName is null
            ? File(response.Stream, response.ContentType)
            : File(response.Stream, response.ContentType, response.FileName);
    }
}
