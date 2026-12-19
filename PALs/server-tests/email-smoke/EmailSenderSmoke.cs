using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Palsys.Server.Identity;

namespace Palsys.Server.Tests.EmailSmoke;

public static class EmailSenderSmoke
{
    private const string PasswordResetSmokeRecipient = "reighlyt05@gmail.com";
    private const string InvalidPasswordResetLink =
        "https://pals.noteriety.top/pals/change?shrededkey=INVALID-MANUAL-SMOKE-TOKEN";

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--send-invalid-password-reset-smoke")
            return await SendInvalidPasswordResetSmokeAsync();

        if (args.Length != 2
            || args[0] != "--send-to"
            || !MailAddress.TryCreate(args[1], out var recipient)
            || !string.Equals(recipient.Address, args[1], StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: EmailSenderSmoke --send-to recipient@example.com");
            return 2;
        }

        if (Environment.GetEnvironmentVariable("PALS_EMAIL_SEND_CONFIRM") != "1")
        {
            Console.Error.WriteLine("Set PALS_EMAIL_SEND_CONFIRM=1 to explicitly allow sending.");
            return 2;
        }

        var sender = Environment.GetEnvironmentVariable("SENDER_EMAIL");
        if (string.IsNullOrWhiteSpace(sender))
        {
            Console.Error.WriteLine("SENDER_EMAIL must be configured.");
            return 2;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SENDER_EMAIL"] = sender,
                ["AWS_REGION"] = Environment.GetEnvironmentVariable("AWS_REGION") ?? "ap-southeast-2",
            })
            .Build();
        var code = RandomNumberGenerator.GetInt32(1_000_000)
            .ToString("D6", CultureInfo.InvariantCulture);

        await new VerificationEmailSender(configuration)
            .SendAsync(recipient.Address, code, CancellationToken.None);
        Console.WriteLine($"SES accepted the test email for {recipient.Address}; the code was not logged.");
        return 0;
    }

    private static async Task<int> SendInvalidPasswordResetSmokeAsync()
    {
        if (Environment.GetEnvironmentVariable("PALS_EMAIL_SEND_CONFIRM") != "1"
            || Environment.GetEnvironmentVariable("PALS_PASSWORD_RESET_SMOKE_CONFIRM") != "1")
        {
            Console.Error.WriteLine(
                "Set both PALS_EMAIL_SEND_CONFIRM=1 and PALS_PASSWORD_RESET_SMOKE_CONFIRM=1 to explicitly allow this SES send.");
            return 2;
        }

        var sender = Environment.GetEnvironmentVariable("SENDER_EMAIL");
        if (!string.Equals(sender?.Trim(), "noreply@noteriety.top", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("SENDER_EMAIL must be noreply@noteriety.top for this password-reset smoke test.");
            return 2;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SENDER_EMAIL"] = sender,
                ["AWS_REGION"] = Environment.GetEnvironmentVariable("AWS_REGION") ?? "ap-southeast-2",
            })
            .Build();
        await new PasswordChangeEmailSender(configuration)
            .SendAsync(PasswordResetSmokeRecipient, InvalidPasswordResetLink, CancellationToken.None);
        Console.WriteLine($"SES accepted the invalid-link password reset smoke email for {PasswordResetSmokeRecipient}.");
        return 0;
    }
}
