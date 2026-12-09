using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.OpenApi;
using Palsys.Server;
using Palsys.Server.Configuration;
using Palsys.Server.Data;
using Palsys.Server.Identity;
using Palsys.Server.Services;

var processEnvironmentKeys = Environment.GetEnvironmentVariables()
    .Keys
    .Cast<object>()
    .Select(key => key.ToString())
    .Where(key => !string.IsNullOrWhiteSpace(key)
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
    .Cast<string>()
    .ToHashSet(StringComparer.OrdinalIgnoreCase);
LoadDotEnv(YamlEnvironment.ResolvePath(".env"), processEnvironmentKeys);
YamlEnvironment.Load("config.yaml", processEnvironmentKeys);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = "public"
});

builder.WebHost.UseUrls(
    $"http://{Environment.GetEnvironmentVariable("BIND_ADDRESS") ?? "127.0.0.1"}:{Environment.GetEnvironmentVariable("PORT") ?? "8432"}");
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TotpConfig.Load(builder.Configuration));
builder.Services.AddSingleton<VerificationEmailSender>();
builder.Services.AddSingleton<PasswordChangeEmailSender>();
builder.Services.AddSingleton<IDeveloperComposedEmailSender, DeveloperComposedEmailSender>();
builder.Services.AddSingleton<PasswordResetStore>();
builder.Services.AddScoped<Hashlocke>();
var dataProtectionPath = Environment.GetEnvironmentVariable("DATA_PROTECTION_KEY_PATH") ?? Path.Combine("storage", "dataprotection");
Directory.CreateDirectory(dataProtectionPath);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath))
    .SetApplicationName("Palsys.Server");
builder.Services.AddDbContext<PalIdentityDbContext>(options =>
    options.UseMySQL(IdentityConnection.Build(builder.Configuration)));
builder.Services.AddIdentity<PalIdentityUser, PalIdentityRole>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 8;
    options.Password.RequireDigit = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
})
    .AddEntityFrameworkStores<PalIdentityDbContext>()
    .AddPasswordValidator<PasswordSymbolValidator>()
    .AddDefaultTokenProviders();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "palsys_identity";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.LoginPath = "/";
});
builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, options =>
{
    options.Cookie.Name = "pals_mfa_pending";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
});
builder.Services.AddScoped<DeveloperIdentityStore>();
builder.Services.AddScoped<ValidatorDeveloperAccessStore>();
builder.Services.AddScoped<MfaReplayStore>();
builder.Services.AddScoped<PalsDataStore>();
builder.Services.AddScoped<IDeveloperUserManagementService, DeveloperUserManagementService>();
builder.Services.AddSingleton<ResourceFileStorage>();
builder.Services.AddHostedService<ChatAuditRetentionService>();
builder.Services.AddHostedService<UserAccountRetentionService>();
builder.Services.AddSingleton<MatchingAlgorithmRegistry>();
builder.Services.AddSingleton<PendingLoginStore>();
builder.Services.AddSingleton<ChatMessageSendQueue>();
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<ChatTypingRegistry>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.Headers["Retry-After"] = "60";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = new { code = "rate_limit_exceeded", message = "Too many requests. Try again shortly." } },
            cancellationToken);
    };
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

var app = builder.Build();

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

if (args.Length == 3 && args[0].Equals("--seed-developer", StringComparison.Ordinal))
{
    Console.Write("Developer password: ");
    var password = ReadPassword();
    if (string.IsNullOrEmpty(password)) throw new InvalidOperationException("A non-empty password is required.");
    await using var seedScope = app.Services.CreateAsyncScope();
    await DeveloperIdentitySeed.RunAsync(args[1], password, args[2], seedScope.ServiceProvider, builder.Configuration);
    return;
}

if (args.Length == 2 && args[0].Equals("--register-dev", StringComparison.Ordinal))
{
    Console.Write("password: ");
    var password = ReadPassword();
    if (string.IsNullOrEmpty(password)) throw new InvalidOperationException("A non-empty password is required.");
    await using var registerScope = app.Services.CreateAsyncScope();
    await DeveloperIdentitySeed.RunAsync(
        args[1],
        password,
        "developer",
        registerScope.ServiceProvider,
        builder.Configuration,
        allowExistingIdentity: false);
    return;
}

if (args.Length > 0 && args[0].Equals("--cli", StringComparison.Ordinal))
{
    await using var cliScope = app.Services.CreateAsyncScope();
    Environment.ExitCode = await ServerCli.RunAsync(args[1..], cliScope.ServiceProvider);
    return;
}

app.UseExceptionHandler();
app.UseRouting();
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? string.Empty;
    var method = context.Request.Method;
    if (!path.StartsWith("/internal/v1/chat/", StringComparison.OrdinalIgnoreCase)
        || (method != HttpMethods.Get && method != HttpMethods.Post))
    {
        await next();
        return;
    }

    var configuredHostKey = builder.Configuration["HOST_SHARED_KEY"] ?? "";
    var providedHostKey = context.Request.Headers["X-Pals-Host-Key"].FirstOrDefault() ?? "";
    var configuredBytes = Encoding.UTF8.GetBytes(configuredHostKey);
    var providedBytes = Encoding.UTF8.GetBytes(providedHostKey);
    if (configuredBytes.Length == 0
        || configuredBytes.Length != providedBytes.Length
        || !CryptographicOperations.FixedTimeEquals(configuredBytes, providedBytes))
    {
        await next();
        return;
    }

    var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    await next();

    try
    {
        await using var auditScope = app.Services.CreateAsyncScope();
        var store = auditScope.ServiceProvider.GetRequiredService<PalsDataStore>();
        var sessionKey = context.Request.Headers["X-Pals-Session"].FirstOrDefault();
        var user = string.IsNullOrWhiteSpace(sessionKey)
            ? null
            : await store.FindSessionUserAsync(sessionKey, CancellationToken.None);
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        long? conversationId = null;
        for (var index = 0; index < segments.Length - 1; index++)
        {
            if (segments[index] == "conversations"
                && long.TryParse(segments[index + 1], out var parsedConversationId))
            {
                conversationId = parsedConversationId;
                break;
            }
        }

        await store.RecordChatApiCallAsync(
            user?.Id,
            conversationId,
            method,
            path,
            context.Response.StatusCode,
            context.Response.StatusCode == StatusCodes.Status429TooManyRequests,
            (int)System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
            CancellationToken.None);
    }
    catch (MySqlConnector.MySqlException exception)
    {
        app.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("ChatApiCallAudit")
            .LogError(exception, "Chat API metadata logging failed.");
    }
});
app.UseRateLimiter();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    var developerApi = context.Request.Path.StartsWithSegments("/dev");
    var anonymousDeveloperAuthentication = context.Request.Path.Equals("/dev/login")
        || context.Request.Path.Equals("/dev/mfa/verify")
        || context.Request.Path.Equals("/dev/logout");
    var pendingMfaSetupRequest = DeveloperSessionPolicy.IsMfaSetupPending(context.User)
        && DeveloperSessionPolicy.AllowsMfaSetupRequest(context.Request.Method, context.Request.Path);
    if (developerApi
        && !anonymousDeveloperAuthentication
        && !pendingMfaSetupRequest
        && !DeveloperSessionPolicy.IsTrustedMfaSession(context.User))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                code = "forbidden",
                message = "Administrator or developer access is required.",
            },
        });
        return;
    }

    if (DeveloperSessionPolicy.IsMfaSetupPending(context.User)
        && !DeveloperSessionPolicy.AllowsMfaSetupRequest(context.Request.Method, context.Request.Path))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                code = "mfa_setup_required",
                message = "Finish authenticator setup before using the developer interface.",
            },
        });
        return;
    }

    await next();
});
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? string.Empty;
    var blockedPaths = new[] { "/controllers/", "/configuration/", "/data/", "/identity/", "/.git/", "/obj/", "/bin/", "/.history/", "/storage/" };
    var blockedSuffixes = new[] { ".cs", ".csproj", ".sln", ".env", ".yaml", ".yml", ".pem", ".key", ".p12", ".pdb" };
    if (path.Contains("..", StringComparison.Ordinal)
        || blockedPaths.Any(segment => path.Contains(segment, StringComparison.OrdinalIgnoreCase))
        || blockedSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var developerPage = path.Equals("/pals.html", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/pages/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/components/telemetry/", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/scripts/pals.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/scripts/live.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/styles/pals.css", StringComparison.OrdinalIgnoreCase);
    if (developerPage && !DeveloperSessionPolicy.IsTrustedMfaSession(context.User))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    if (path.StartsWith("/dev", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/oauth", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Pragma"] = "no-cache";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Frame-Options"] = "DENY";
    }
    if (path.Equals("/pals.html", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/pages/", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/scripts/pals.js", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/scripts/live.js", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();

app.Run();

static void LoadDotEnv(string? path, ISet<string> processEnvironmentKeys)
{
    if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path)) return;
    foreach (var line in System.IO.File.ReadLines(path))
    {
        var value = line.Trim();
        if (value.Length == 0 || value.StartsWith('#')) continue;
        var separator = value.IndexOf('=');
        if (separator <= 0) continue;
        var key = value[..separator].Trim();
        var setting = value[(separator + 1)..].Trim().Trim('"', '\'');
        // Database and host authentication secrets are restricted to server/.env
        // or explicit process environment values.
        if (string.IsNullOrWhiteSpace(key)
            || string.IsNullOrWhiteSpace(setting)
            || !(key.Equals("DB_PASSWORD", StringComparison.OrdinalIgnoreCase)
                || key.Equals("HOST_SHARED_KEY", StringComparison.OrdinalIgnoreCase)
                || key.Equals("SHARED_SECRET", StringComparison.OrdinalIgnoreCase))
            || processEnvironmentKeys.Contains(key)) continue;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
        {
            Environment.SetEnvironmentVariable(key, setting);
            processEnvironmentKeys.Add(key);
        }

    }
}

static string ChatRateLimitKey(HttpContext context)
{
    var sessionKey = context.Request.Headers["X-Pals-Session"].ToString();
    if (string.IsNullOrWhiteSpace(sessionKey))
        return $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

    var digest = SHA256.HashData(Encoding.UTF8.GetBytes(sessionKey));
    return Convert.ToHexString(digest);
}

static string ReadPassword()
{
    var characters = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return characters.ToString();
        }
        if (key.Key == ConsoleKey.Backspace)
        {
            if (characters.Length > 0) characters.Length--;
            continue;
        }
        if (!char.IsControl(key.KeyChar)) characters.Append(key.KeyChar);
    }
}
