using System.Net;
using System.Net.Mail;
using System.Text;
using Application.Email;
using Microsoft.Extensions.Options;

namespace Web.Api.Services;

/// <summary>
///     Resend transactional email sender. Sends through the Resend SMTP server
///     (smtp.resend.com, STARTTLS) with the username "resend" and the API key as
///     the password. When no API key is configured the message is only logged, so
///     local development and tests keep working.
/// </summary>
public sealed class ResendEmailSender(
    IOptions<EmailOptions> options,
    ILogger<ResendEmailSender> logger) : IEmailSender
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
                message.To, message.Subject);
            return false;
        }

        var fromEmail = NormalizeFromAddress(Settings.FromEmail);
        var from = string.IsNullOrWhiteSpace(Settings.FromName)
            ? new MailAddress(fromEmail)
            : new MailAddress(fromEmail, Settings.FromName, Encoding.UTF8);

        try
        {
            using var mail = new MailMessage
            {
                From = from,
                Subject = message.Subject,
                SubjectEncoding = Encoding.UTF8,
                Body = message.Html,
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = true,
            };
            mail.To.Add(new MailAddress(message.To.Trim()));
            if (!string.IsNullOrWhiteSpace(message.ReplyTo))
                mail.ReplyToList.Add(new MailAddress(message.ReplyTo.Trim()));

            var host = string.IsNullOrWhiteSpace(Settings.SmtpHost)
                ? EmailOptions.DefaultSmtpHost
                : Settings.SmtpHost.Trim();
            var port = Settings.SmtpPort <= 0 ? EmailOptions.DefaultSmtpPort : Settings.SmtpPort;

            using var client = new SmtpClient(host, port)
            {
                EnableSsl = true,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(SmtpUser, Settings.ApiKey.Trim()),
                Timeout = 30000,
            };

            await client.SendMailAsync(mail, ct);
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
