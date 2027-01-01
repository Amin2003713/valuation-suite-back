namespace Application.Email;

/// <summary>Resend settings (appsettings "Resend" section or env vars).</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Resend";

    /// <summary>Resend API key (re_...). Empty = sending is disabled and only logged.</summary>
    public string ApiKey { get; set; } = "re_Dnz4CiFP_PDckSeN9LmBVRiQLuAv4h1Nw";

    /// <summary>Verified sender address on Resend.</summary>
    public string FromEmail { get; set; } = "support@herdok.com";

    /// <summary>Display name shown in the inbox.</summary>
    public string FromName { get; set; } = "Arjip";

    /// <summary>Where contact-form alerts and internal notices go (optional).</summary>
    public string NotifyEmail { get; set; } = string.Empty;

    /// <summary>Public web app URL used for links inside emails.</summary>
    public string AppUrl { get; set; } = "https://herdok.com";

    /// <summary>Resend SMTP host. The SMTP username is "resend" and the password is the API key.</summary>
    public const string DefaultSmtpHost = "smtp.resend.com";

    /// <summary>Resend SMTP port with STARTTLS.</summary>
    public const int DefaultSmtpPort = 587;

    public string SmtpHost { get; set; } = DefaultSmtpHost;

    public int SmtpPort { get; set; } = DefaultSmtpPort;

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
