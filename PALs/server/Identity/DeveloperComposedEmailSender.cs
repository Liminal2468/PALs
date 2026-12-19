using System.Net.Mail;
using System.Text.Encodings.Web;
using Amazon;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;

namespace Palsys.Server.Identity;

public interface IDeveloperComposedEmailSender
{
    Task SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken);
}

public sealed class DeveloperComposedEmailSender(IConfiguration configuration) : IDeveloperComposedEmailSender
{
    private const string SenderAddress = "noreply@noteriety.top";

    public async Task SendAsync(
        string recipient,
        string subject,
        string body,
        CancellationToken cancellationToken)
    {
        if (!MailAddress.TryCreate(recipient, out var address)
            || !string.Equals(address.Address, recipient, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The saved account email is not valid.", nameof(recipient));
        if (string.IsNullOrWhiteSpace(subject)
            || subject.Length > 120
            || subject.Any(char.IsControl))
            throw new ArgumentException("The email subject is invalid.", nameof(subject));
        if (string.IsNullOrWhiteSpace(body) || body.Length > 10_000)
            throw new ArgumentException("The email body is invalid.", nameof(body));

        var sender = configuration["SENDER_EMAIL"]?.Trim();
        if (!string.Equals(sender, SenderAddress, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SENDER_EMAIL must be configured as {SenderAddress}.");

        var regionName = configuration["AWS_REGION"];
        if (string.IsNullOrWhiteSpace(regionName))
            regionName = "ap-southeast-2";
        var templatePath = Path.Combine(AppContext.BaseDirectory, "Identity", "email", "admin-message.html");
        var template = await File.ReadAllTextAsync(templatePath, cancellationToken);
        var encodedBody = HtmlEncoder.Default.Encode(body.Trim())
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "<br>\n", StringComparison.Ordinal);
        var html = template
            .Replace("{{ email_subject }}", HtmlEncoder.Default.Encode(subject.Trim()), StringComparison.Ordinal)
            .Replace("{{ email_body }}", encodedBody, StringComparison.Ordinal);

        using var ses = new AmazonSimpleEmailServiceV2Client(new AmazonSimpleEmailServiceV2Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(regionName),
        });
        await ses.SendEmailAsync(new SendEmailRequest
        {
            FromEmailAddress = SenderAddress,
            Destination = new Destination { ToAddresses = [address.Address] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = subject.Trim(), Charset = "UTF-8" },
                    Body = new Body
                    {
                        Html = new Content { Data = html, Charset = "UTF-8" },
                        Text = new Content { Data = body.Trim(), Charset = "UTF-8" },
                    },
                },
            },
        }, cancellationToken);
    }
}
