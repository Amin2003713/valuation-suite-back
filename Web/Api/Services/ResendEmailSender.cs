using Application.Email;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Web.Api.Services;

/// <summary>
///     Resend transactional email sender. Sends through the Resend SMTP server
///     (smtp.resend.com) with the username "resend" and the API key as the
///     password. MailKit is used because .NET's SmtpClient does not send the
///     login when the server offers AUTH only after STARTTLS. When no API key is
///     configured the message is only logged, so local development and tests
///     keep working.
/// </summary>
public sealed class ResendEmailSender(
    IOptions<EmailOptions> options,
    ILogger<ResendEmailSender> logger
) : IEmailSender
{
    private const string SmtpUser = "resend";

    private EmailOptions Settings => options.Value;

    public bool IsConfigured => Settings.IsConfigured;

    public async Task<bool> SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message.To))
            return false;

        if (!IsConfigured)
        {
            logger.LogWarning(
                "Email skipped (Resend:ApiKey is not configured). To={To} Subject={Subject}",
                message.To,
                message.Subject);

            return false;
        }

        var fromEmail = NormalizeFromAddress(Settings.FromEmail);

        try
        {
            var mime = new MimeMessage();
            mime.From.Add(string.IsNullOrWhiteSpace(Settings.FromName)
                ? new MailboxAddress(string.Empty,      fromEmail)
                : new MailboxAddress(Settings.FromName, fromEmail));

            mime.To.Add(MailboxAddress.Parse(message.To.Trim()));
            if (!string.IsNullOrWhiteSpace(message.ReplyTo))
                mime.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo.Trim()));

            mime.Subject = message.Subject;

            var body = new BodyBuilder
            {
                HtmlBody = message.Html,
            };

            if (!string.IsNullOrWhiteSpace(message.Text))
                body.TextBody = message.Text;

            mime.Body = body.ToMessageBody();

            var host = string.IsNullOrWhiteSpace(Settings.SmtpHost)
                ? EmailOptions.DefaultSmtpHost
                : Settings.SmtpHost.Trim();

            var port = Settings.SmtpPort <= 0 ? EmailOptions.DefaultSmtpPort : Settings.SmtpPort;

            using var client = new SmtpClient
            {
                Timeout = 30000,
                // The container cannot currently retrieve certificate
                // revocation information (CRL).
                // Keep TLS certificate and hostname validation enabled.
                CheckCertificateRevocation = false,RequireTLS = false
            };

            // Auto: implicit TLS on port 465, STARTTLS on 587.
            await client.ConnectAsync(host, port, SecureSocketOptions.Auto, ct);
            await client.AuthenticateAsync(SmtpUser, Settings.ApiKey.Trim(), ct);
            await client.SendAsync(new SmtpSendRequest(mime), ct);
            await client.DisconnectAsync(true, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Resend SMTP send failed for {To}", message.To);
            return false;
        }
    }

    /// <summary>
    ///     Resend requires a full sender address. Deployments sometimes configure
    ///     only the verified domain (e.g. "mail.example.com"); prefix a noreply
    ///     mailbox so the message is valid instead of being rejected.
    /// </summary>
    private static string NormalizeFromAddress(string? configured)
    {
        var value = configured?.Trim() ?? string.Empty;
        if (value.Length == 0) return "onboarding@resend.dev";
        if (value.Contains('@')) return value;

        return $"noreply@{value.TrimStart('@')}";
    }
}