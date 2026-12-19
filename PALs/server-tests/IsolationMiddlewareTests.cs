using Mentos.Host.Webend;
using Microsoft.AspNetCore.Http;

namespace MatchingAlgorithms.Tests;

public sealed class IsolationMiddlewareTests
{
    [Fact]
    public async Task ResourceUploadAllowsSameOriginMultipartRequests()
    {
        var context = Request("/api/v1/resources/upload", "multipart/form-data; boundary=----PALsBoundary");
        var reachedDownstream = false;
        var middleware = new IsolationMiddleware(_ =>
        {
            reachedDownstream = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(reachedDownstream);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task ResourceUploadRejectsJsonRequestsWithMultipartRequirement()
    {
        var context = Request("/api/v1/resources/upload", "application/json");
        var reachedDownstream = false;
        var middleware = new IsolationMiddleware(_ =>
        {
            reachedDownstream = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.False(reachedDownstream);
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, context.Response.StatusCode);
    }

    [Fact]
    public async Task OtherApiWritesContinueToRejectMultipartRequests()
    {
        var context = Request("/api/v1/resources", "multipart/form-data; boundary=----PALsBoundary");
        var reachedDownstream = false;
        var middleware = new IsolationMiddleware(_ =>
        {
            reachedDownstream = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.False(reachedDownstream);
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, context.Response.StatusCode);
    }

    private static DefaultHttpContext Request(string path, string contentType)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        context.Request.Host = new HostString("pals.test");
        context.Request.Headers.Origin = "https://pals.test";
        context.Request.ContentType = contentType;
        context.Request.ContentLength = 100;
        return context;
    }
}
