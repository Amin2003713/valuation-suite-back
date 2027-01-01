
using Application.Email;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Web.Api.Services;

/// <summary>
/// Sends transactional emails through Resend SMTP.
/// Username: resend
/// Password: Resend API key.
/// </summary>
public sealed class ResendEmailSender(
    IOptions<EmailOptions> options,
    ILogger<ResendEmailSender> logger
) : IEmailSender
{
    private const string SmtpUsername = "resend";

    private EmailOptions Settings => options.Value;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Settings.ApiKey) &&
        !string.IsNullOrWhiteSpace(Settings.FromEmail);

    public async Task<bool> SendAsync(
        EmailMessage message,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message.To))
        {
            logger.LogWarning("Email sending skipped: recipient is empty.");
            return false;
        }

        if (!IsConfigured)
        {
            logger.LogWarning(
                "Email sending skipped: Resend configuration is incomplete.");

            return false;
        }

        try
        {
            var host = string.IsNullOrWhiteSpace(Settings.SmtpHost)
                ? "smtp.resend.com"
                : Settings.SmtpHost.Trim();

            // Port 465 uses implicit TLS.
            var port = Settings.SmtpPort <= 0
                ? 465
                : Settings.SmtpPort;

            var apiKey = Settings.ApiKey.Trim();

            var fromEmail = NormalizeFromAddress(Settings.FromEmail);

            var mime = BuildMessage(message, fromEmail);

            using var client = new SmtpClient
            {
                Timeout = 30_000,
                
                // Keep TLS certificate and hostname validation enabled.
                // Disable only certificate revocation checks.
                CheckCertificateRevocation = false ,RequireTLS = false
            };

            // Equivalent to Nodemailer:
            // secure: true
            // port: 465
            await client.ConnectAsync(
                host,
                port,
                SecureSocketOptions.Auto,
                ct);

            await client.AuthenticateAsync(
                SmtpUsername,
                apiKey,
                ct);

            var messageId = await client.SendAsync(
                new SmtpSendRequest(mime),
                ct);

            await client.DisconnectAsync(true, ct);

            logger.LogInformation(
                "Email successfully submitted to Resend. " +
                "Recipient={To}, MessageId={MessageId}",
                message.To,
                messageId);

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Resend SMTP send failed. Recipient={To}",
                message.To);

            return false;
        }
    }

    private MimeMessage BuildMessage(
        EmailMessage message,
        string fromEmail)
    {
        var mime = new MimeMessage();

        mime.From.Add(
            string.IsNullOrWhiteSpace(Settings.FromName)
                ? MailboxAddress.Parse(fromEmail)
                : new MailboxAddress(Settings.FromName, fromEmail));

        mime.To.Add(MailboxAddress.Parse(message.To.Trim()));

        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
        {
            mime.ReplyTo.Add(
                MailboxAddress.Parse(message.ReplyTo.Trim()));
        }

        mime.Subject = message.Subject ?? string.Empty;

        var body = new BodyBuilder
        {
            HtmlBody = message.Html
        };

        if (!string.IsNullOrWhiteSpace(message.Text))
        {
            body.TextBody = message.Text;
        }

        mime.Body = body.ToMessageBody();

        return mime;
    }

    private static string NormalizeFromAddress(string configured)
    {
        var value = configured.Trim();

        if (!MailboxAddress.TryParse(value, out var address) ||
            string.IsNullOrWhiteSpace(address.Address))
        {
            throw new InvalidOperationException(
                "Email:FromEmail must be a valid email address.");
        }

        return address.Address;
    }
}
