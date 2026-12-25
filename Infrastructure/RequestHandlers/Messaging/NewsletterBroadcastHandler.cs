using Application.Email;
using Application.Interfaces.Base;
using Application.Messaging;
using Common.Exceptions;
using Domain.Messaging;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace RequestHandlers.Messaging;

/// <summary>
///     Sends an admin-composed newsletter to every active subscriber.
///     Sends sequentially and counts failures; a single bad address never stops the rest.
/// </summary>
public sealed class SendNewsletterBroadcastHandler(
    IQueryRepository<NewsletterSubscriber> subscribers,
    IEmailSender emailSender,
    IOptions<EmailOptions> emailOptions)
    : IRequestHandler<SendNewsletterBroadcastCommand, NewsletterBroadcastResult>
{
    public async Task<NewsletterBroadcastResult> Handle(SendNewsletterBroadcastCommand request, CancellationToken ct)
    {
        var subject = (request.Subject ?? string.Empty).Trim();
        var body = (request.Body ?? string.Empty).Trim();

        if (subject.Length is < 3 or > 180)
            throw new ValuationException("موضوع خبرنامه باید بین ۳ تا ۱۸۰ نویسه باشد.");
        if (body.Length is < 5 or > 10000)
            throw new ValuationException("متن خبرنامه باید بین ۵ تا ۱۰۰۰۰ نویسه باشد.");
        if (!emailSender.IsConfigured)
            throw new ValuationException("سرویس ایمیل (Resend) پیکربندی نشده است.");

        var appUrl = (emailOptions.Value.AppUrl ?? "http://localhost:3000").TrimEnd('/');
        var (mailSubject, html, text) = EmailTemplates.NewsletterBroadcast(subject, body, appUrl);

        var recipients = await subscribers.TableNoTracking
            .Where(s => s.IsActive && s.ConsentGiven)
            .Select(s => s.Email)
            .ToListAsync(ct);

        var sent = 0;
        var failed = 0;
        foreach (var to in recipients)
        {
            if (await emailSender.SendAsync(new EmailMessage(to, mailSubject, html, text), ct))
                sent++;
            else
                failed++;
        }

        return new NewsletterBroadcastResult(recipients.Count, sent, failed);
    }
}
