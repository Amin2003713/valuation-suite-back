namespace Application.Email;

/// <summary>Resend settings (appsettings "Resend" section or env vars).</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Resend";

    /// <summary>Resend API key (re_...). Empty = sending is disabled and only logged.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Verified sender address on Resend.</summary>
    public string FromEmail { get; set; } = "onboarding@resend.dev";

    /// <summary>Display name shown in the inbox.</summary>
    public string FromName { get; set; } = "Arjip";

    /// <summary>Where contact-form alerts and internal notices go (optional).</summary>
    public string NotifyEmail { get; set; } = string.Empty;

    /// <summary>Public web app URL used for links inside emails.</summary>
    public string AppUrl { get; set; } = "http://localhost:3000";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>One outgoing transactional email.</summary>
public sealed record EmailMessage(
    string To,
    string Subject,
    string Html,
    string? Text = null,
    string? ReplyTo = null);

/// <summary>Provider-agnostic email sender (Resend in the web host).</summary>
public interface IEmailSender
{
    bool IsConfigured { get; }

    /// <summary>
    ///     Sends one message. Returns false when sending is disabled or the provider
    ///     rejects the request; never throws so main actions (register, subscribe) do
    ///     not fail because of an email outage.
    /// </summary>
    Task<bool> SendAsync(EmailMessage message, CancellationToken ct = default);
}
