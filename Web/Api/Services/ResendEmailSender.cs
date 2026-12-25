using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Application.Email;
using Microsoft.Extensions.Options;

namespace Web.Api.Services;

/// <summary>
///     Resend transactional email sender. Sends through the Resend HTTP API with
///     the named "Resend" HttpClient, whose connections resolve api.resend.com via
///     Cloudflare/Google DNS-over-HTTPS (see <see cref="ResendHttpHandler"/>) — the
///     system DNS of Iranian servers cannot resolve or reach the API reliably.
///     When no API key is configured the message is only logged, so local
///     development and tests keep working.
/// </summary>
public sealed class ResendEmailSender(
    IHttpClientFactory httpClientFactory,
    IOptions<EmailOptions> options,
    ILogger<ResendEmailSender> logger) : IEmailSender
{
    private const string ApiUrl = "https://api.resend.com/emails";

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
            ? fromEmail
            : $"{Settings.FromName} <{fromEmail}>";

        var payload = new Dictionary<string, object?>
        {
            ["from"] = from,
            ["to"] = new[] { message.To.Trim() },
            ["subject"] = message.Subject,
            ["html"] = message.Html,
        };
        if (!string.IsNullOrWhiteSpace(message.Text)) payload["text"] = message.Text;
        if (!string.IsNullOrWhiteSpace(message.ReplyTo)) payload["reply_to"] = message.ReplyTo.Trim();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ApiUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Settings.ApiKey.Trim());

            var client = httpClientFactory.CreateClient("Resend");
            using var response = await client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return true;

            var body = await response.Content.ReadAsStringAsync(ct);
            if (body.Length > 500) body = body[..500];
            logger.LogError(
                "Resend rejected email to {To}: HTTP {Status} {Body}",
                message.To, (int)response.StatusCode, body);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Resend request failed for {To}", message.To);
            return false;
        }
    }

    /// <summary>
    ///     Resend requires a full sender address. Deployments sometimes configure
    ///     only the verified domain (e.g. "mail.example.com"); prefix a noreply
    ///     mailbox so the request is valid instead of being rejected with 422.
    /// </summary>
    private static string NormalizeFromAddress(string? configured)
    {
        var value = configured?.Trim() ?? string.Empty;
        if (value.Length == 0) return "onboarding@resend.dev";
        if (value.Contains('@')) return value;
        return $"noreply@{value.TrimStart('@')}";
    }
}
