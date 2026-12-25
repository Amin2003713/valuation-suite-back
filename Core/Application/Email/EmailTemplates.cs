using System.Net;

namespace Application.Email;

/// <summary>
///     Bilingual (fa primary, en secondary) HTML templates for transactional mail.
///     Every user-supplied value is HTML-encoded before it enters the template.
/// </summary>
public static class EmailTemplates
{
    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static string Shell(string title, string bodyHtml, string? footerNote = null) => $"""
        <!doctype html>
        <html lang="fa" dir="rtl">
        <head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"></head>
        <body style="margin:0;padding:24px;background:#f6f3fb;font-family:Tahoma,Segoe UI,Arial,sans-serif;color:#241c35;">
          <div style="max-width:600px;margin:0 auto;background:#ffffff;border:1px solid #e5dcef;border-radius:14px;overflow:hidden;">
            <div style="padding:18px 22px;background:linear-gradient(135deg,#6b4fc3,#3f2a78);color:#fff;">
              <div style="font-size:17px;font-weight:800;">Arjip</div>
              <div style="font-size:12px;opacity:.85;margin-top:2px;">{E(title)}</div>
            </div>
            <div style="padding:24px 22px;font-size:14px;line-height:1.85;">
              {bodyHtml}
            </div>
            <div style="padding:14px 22px;border-top:1px solid #eee7f5;font-size:11px;color:#7a6e90;">
              {E(footerNote ?? "این پیام خودکار است؛ پاسخ به آن لازم نیست. / Automated message, no reply needed.")}
            </div>
          </div>
        </body>
        </html>
        """;

    private static string CodeBox(string code) => $"""
        <div style="margin:16px 0;padding:14px;border:1px dashed #b9a3e8;border-radius:10px;background:#f6f1ff;text-align:center;">
          <div style="font-size:28px;font-weight:800;letter-spacing:8px;direction:ltr;color:#4c2f9b;">{E(code)}</div>
        </div>
        """;

    public static (string Subject, string Html, string Text) Welcome(string name, string appUrl, bool promoPro) =>
        (
            "خوش آمدید به Arjip / Welcome to Arjip",
            Shell(
                "خوش آمدید",
                $"""
                <p>سلام {E(name)} جان،</p>
                <p>حساب شما با موفقیت ساخته شد. از داشبورد می‌توانید ابزارهای ارزیابی را اجرا کنید و نتیجه‌ها را ذخیره و مقایسه کنید.</p>
                {(promoPro ? "<p style=\"color:#2E7D4F;font-weight:700;\">دورهٔ استفادهٔ رایگان فعال است: حساب شما در این دوره Pro است.</p>" : "")}
                <p><a href="{E(appUrl)}/dashboard" style="display:inline-block;padding:10px 18px;border-radius:8px;background:#6b4fc3;color:#fff;text-decoration:none;font-weight:700;">رفتن به داشبورد</a></p>
                <hr style="border:none;border-top:1px solid #eee7f5;margin:18px 0;">
                <p dir="ltr" style="text-align:left;">Hello {E(name)}, your account is ready. Open your dashboard to run tools and save results.</p>
                """),
            $"سلام {name}، حساب شما ساخته شد. داشبورد: {appUrl}/dashboard\nHello {name}, your account is ready: {appUrl}/dashboard");

    public static (string Subject, string Html, string Text) NewsletterWelcome(string email, string appUrl) =>
        (
            "عضویت در خبرنامه Arjip / Welcome to the Arjip newsletter",
            Shell(
                "خبرنامه",
                $"""
                <p>از عضویت شما در خبرنامه سپاسگزاریم.</p>
                <p>یافته‌های آموزشی، تغییرات ابزارها و راهنمای استفاده را برایتان می‌فرستیم.</p>
                <p><a href="{E(appUrl)}/tools" style="display:inline-block;padding:10px 18px;border-radius:8px;background:#6b4fc3;color:#fff;text-decoration:none;font-weight:700;">دیدن ابزارها</a></p>
                <hr style="border:none;border-top:1px solid #eee7f5;margin:18px 0;">
                <p dir="ltr" style="text-align:left;">Thanks for subscribing to the Arjip newsletter ({E(email)}).</p>
                """),
            $"از عضویت شما سپاسگزاریم.\nThanks for subscribing to the Arjip newsletter.");

    public static (string Subject, string Html, string Text) PasswordResetCode(string name, string code, int minutes) =>
        (
            "کد بازیابی رمز عبور / Password reset code",
            Shell(
                "بازیابی رمز عبور",
                $"""
                <p>سلام {E(name)} جان،</p>
                <p>برای ساختن رمز عبور جدید از کد زیر استفاده کنید. این کد تا {minutes} دقیقه معتبر است.</p>
                {CodeBox(code)}
                <p>اگر شما درخواست نداده‌اید، این پیام را نادیده بگیرید؛ رمز فعلی شما تغییر نمی‌کند.</p>
                <hr style="border:none;border-top:1px solid #eee7f5;margin:18px 0;">
                <p dir="ltr" style="text-align:left;">Hello {E(name)}, use the code above to reset your password. It expires in {minutes} minutes.</p>
                """),
            $"کد بازیابی رمز عبور: {code} (تا {minutes} دقیقه معتبر است)\nPassword reset code: {code} (valid for {minutes} minutes)");

    public static (string Subject, string Html, string Text) PasswordChanged(string name) =>
        (
            "رمز عبور شما تغییر کرد / Your password was changed",
            Shell(
                "تغییر رمز عبور",
                $"""
                <p>سلام {E(name)} جان،</p>
                <p>رمز عبور حساب شما با موفقیت تغییر کرد. اگر شما این کار را انجام نداده‌اید، فوراً با پشتیبانی تماس بگیرید.</p>
                <hr style="border:none;border-top:1px solid #eee7f5;margin:18px 0;">
                <p dir="ltr" style="text-align:left;">Hello {E(name)}, your password was changed successfully. Contact support if this was not you.</p>
                """),
            $"رمز عبور حساب شما تغییر کرد. / Your password was changed.");

    public static (string Subject, string Html, string Text) ContactAck(string name) =>
        (
            "پیام شما دریافت شد / We received your message",
            Shell(
                "تماس با ما",
                $"""
                <p>سلام {E(name)} جان،</p>
                <p>پیام شما دریافت شد. تیم پشتیبانی در اولین فرصت پاسخ می‌دهد.</p>
                <hr style="border:none;border-top:1px solid #eee7f5;margin:18px 0;">
                <p dir="ltr" style="text-align:left;">Hello {E(name)}, we received your message. Our support team will reply soon.</p>
                """),
            "پیام شما دریافت شد. / We received your message.");

    public static (string Subject, string Html, string Text) AdminContactAlert(
        string name, string email, string? subject, string message) =>
        (
            $"پیام جدید از {name} / New contact message",
            Shell(
                "پیام جدید",
                $"""
                <p><b>فرستنده:</b> {E(name)}</p>
                <p><b>ایمیل:</b> <span dir="ltr">{E(email)}</span></p>
                {(string.IsNullOrWhiteSpace(subject) ? "" : $"<p><b>موضوع:</b> {E(subject)}</p>")}
                <p><b>متن:</b></p>
                <p style="white-space:pre-wrap;">{E(message)}</p>
                """),
            $"پیام جدید از {name} ({email})\n{message}");

    public static (string Subject, string Html, string Text) NewsletterBroadcast(string subject, string body, string appUrl) =>
        (
            subject,
            Shell(
                subject,
                $"""
                {string.Join("", body.Replace("\r", "").Split('\n').Select(line =>
                    string.IsNullOrWhiteSpace(line)
                        ? "<br>"
                        : $"<p>{E(line)}</p>"))}
                <p style="margin-top:18px;"><a href="{E(appUrl)}/dashboard" style="display:inline-block;padding:10px 18px;border-radius:8px;background:#6b4fc3;color:#fff;text-decoration:none;font-weight:700;">رفتن به داشبورد</a></p>
                """),
            body + $"\n\n{appUrl}/dashboard");
}
