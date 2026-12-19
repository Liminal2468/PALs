using System.Threading.RateLimiting;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Mentos.Host.Webend;
using Mentos.Host.Configuration;

var processEnvironmentKeys = Environment.GetEnvironmentVariables()
    .Keys
    .Cast<object>()
    .Select(key => key.ToString())
    .Where(key => !string.IsNullOrWhiteSpace(key)
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
    .Cast<string>()
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
LoadDotEnv(YamlEnvironment.ResolvePath(".env"), processEnvironmentKeys);
YamlEnvironment.Load("config.yaml");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = "public"
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    options.KnownProxies.Add(System.Net.IPAddress.Loopback);
    options.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
});
builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);
builder.WebHost.UseUrls(
    $"http://{Environment.GetEnvironmentVariable("BIND_ADDRESS") ?? "127.0.0.1"}:{Environment.GetEnvironmentVariable("PORT") ?? "8000"}");
builder.Services.AddControllersWithViews();
builder.Services.AddProblemDetails();
builder.Services
    .AddAuthentication(PalsSessionAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, PalsSessionAuthenticationHandler>(
        PalsSessionAuthenticationHandler.SchemeName,
        _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("PalsUser", policy =>
        policy.RequireAuthenticatedUser().RequireRole("student", "tutor", "tutee", "admin", "developer"));
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("authentication", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
    options.AddPolicy("chat-read", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            ChatRateLimitKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
});
builder.Services.AddHttpClient("dbserv", client =>
{
    client.BaseAddress = new Uri(Environment.GetEnvironmentVariable("DBSERV_URL") ?? "http://127.0.0.1:8100");
    client.Timeout = TimeSpan.FromSeconds(30);
}).AddHttpMessageHandler<RequestTelemetryHandler>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<RequestTelemetryStore>();
builder.Services.AddTransient<RequestTelemetryHandler>();
builder.Services.AddSingleton<HostDbservClient>();

var app = builder.Build();

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseExceptionHandler();
app.UseRouting();
app.UseMiddleware<IncomingApiTelemetryMiddleware>();
app.UseWebendIsolation();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseStaticFiles();
app.MapControllers();
app.MapFallbackToController("NotFoundPage", "Site");

app.Run();

static void LoadDotEnv(string? path, ISet<string> processEnvironmentKeys)
{
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
    foreach (var line in File.ReadLines(path))
    {
        var value = line.Trim();
        if (value.Length == 0 || value.StartsWith('#')) continue;
        var separator = value.IndexOf('=');
        if (separator <= 0) continue;
        var key = value[..separator].Trim();
        var setting = value[(separator + 1)..].Trim().Trim('"', '\'');
        if (!key.Equals("HOST_SHARED_KEY", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(setting)
            || processEnvironmentKeys.Contains(key)
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
        {
            continue;
        }

        Environment.SetEnvironmentVariable(key, setting);
    }
}

static string ChatRateLimitKey(HttpContext context)
{
    if (!context.Request.Cookies.TryGetValue(PalsSessionAuthenticationHandler.SessionCookie, out var sessionKey)
        || string.IsNullOrWhiteSpace(sessionKey))
        return $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

    var digest = SHA256.HashData(Encoding.UTF8.GetBytes(sessionKey));
    return Convert.ToHexString(digest);
}
