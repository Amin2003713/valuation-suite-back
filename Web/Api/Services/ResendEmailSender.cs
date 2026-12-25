using Application.Email;
using Microsoft.Extensions.Options;
using Resend;
using EmailMessage = Application.Email.EmailMessage;

namespace Web.Api.Services;

/// <summary>
///     Resend transactional email sender built on the official Resend .NET SDK
///     (NuGet package "Resend"). When no API key is configured the message is
///     only logged, so local development and tests keep working.
/// </summary>
public sealed class ResendEmailSender(
    IResend resend,
    IOptions<EmailOptions> options,
    ILogger<ResendEmailSender> logger) : IEmailSender
{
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

        var from = string.IsNullOrWhiteSpace(Settings.FromName)
            ? Settings.FromEmail
            : $"{Settings.FromName} <{Settings.FromEmail}>";

        var email = new Resend.EmailMessage
        {
            From = from,
            To = message.To.Trim(),
            Subject = message.Subject,
            HtmlBody = message.Html,
            TextBody = message.Text,
        };

        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
            email.ReplyTo = message.ReplyTo.Trim();

        try
        {
            var response = await resend.EmailSendAsync(email, ct);
            if (response.Success)
                return true;

            logger.LogError(
                "Resend rejected email to {To}: {Error}",
                message.To, response.Exception?.Message ?? "unknown error");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Resend request failed for {To}", message.To);
            return false;
        }
    }
}
