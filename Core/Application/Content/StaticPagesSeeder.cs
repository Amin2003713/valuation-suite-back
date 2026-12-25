using Application.Tools.Seeding;
using Domain.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Content;

/// <summary>
///     Seeds the footer content pages (about, contact, legal pages) once. Rows
///     carry empty bodies when no default HTML is provided — the public page
///     then keeps its built-in content until an admin writes HTML in the Pages
///     section. Existing rows are never overwritten (admin edits win).
/// </summary>
public static class StaticPagesSeeder
{
    private sealed record SeedPage(string Slug, string TitleFa, string TitleEn, int SortOrder, string BodyFa);

    private static readonly SeedPage[] Pages =
    [
        new("about", "درباره ما", "About us", 10, ""),
        new("contact", "تماس با ما", "Contact", 20, ""),
        new("privacy-policy", "سیاست حفظ حریم خصوصی", "Privacy policy", 30,
            "<h2>داده‌هایی که جمع‌آوری می‌کنیم</h2>" +
            "<p>هنگام ثبت‌نام: نام، ایمیل و اطلاعات شرکت (اختیاری). هنگام پرداخت: شناسه پرداخت از درگاه — اطلاعات کارت بانکی هرگز روی سرورهای ما ذخیره نمی‌شود. فرم تماس و خبرنامه: نام، ایمیل و متن پیام. کوکی‌ها: فقط بر اساس انتخاب شما (ضروری / تحلیلی / تبلیغاتی).</p>" +
            "<h2>استفاده از داده‌ها</h2>" +
            "<p>ارائه خدمات ابزارها، پشتیبانی، امور مالی و اشتراک؛ ارسال خبرنامه فقط با رضایت و با امکان لغو عضویت در هر زمان.</p>" +
            "<h2>حفظ و اشتراک‌گذاری</h2>" +
            "<p>داده‌ها روی سرورهای ما و پردازنده پرداخت (زرین‌پال) نگهداری می‌شوند و به جز برای الزامات قانونی به شخص ثالث دیگری منتقل نمی‌شود.</p>" +
            "<h2>حقوق شما</h2>" +
            "<p>درخواست دریافت، اصلاح یا حذف داده‌های خود را از صفحه <a href=\"/contact\">تماس با ما</a> مطرح کنید. برای مدیریت کوکی‌ها از «تنظیمات کوکی» در پایین هر صفحه استفاده کنید.</p>"),
        new("terms", "شرایط استفاده", "Terms", 40,
            "<h2>پذیرش شرایط</h2>" +
            "<p>با ایجاد حساب یا استفاده از ابزارها، شرایط زیر را می‌پذیرید. اگر با شرایط موافق نیستید، از ابزارها استفاده نکنید.</p>" +
            "<h2>ماهیت خروجی ابزارها</h2>" +
            "<p>خروجی‌ها مدل‌سازی مالی ارزیابی‌محور است و توصیه سرمایه‌گذاری یا سند رسمی ارزش‌گذاری نیست. تصمیم نهایی و مسئولیت آن با کاربر است.</p>" +
            "<h2>اشتراک و پرداخت</h2>" +
            "<p>پلن Pro و دسترسی‌های پیشرفته طبق قیمت‌گذاری منتشرشده در صفحه <a href=\"/pricing\">قیمت‌گذاری</a> فروش می‌شوند؛ پرداخت از درگاه زرین‌پال انجام می‌شود.</p>" +
            "<h2>محدودیت استفاده</h2>" +
            "<p>اصلاح، صدور مجوز مجدد، فروش مجدد یا استخراج انبوه داده‌ها مجاز نیست.</p>"),
        new("cookie-policy", "سیاست کوکی‌ها", "Cookie policy", 50,
            "<h2>دسته‌های کوکی</h2>" +
            "<ul><li><strong>ضروری (همیشه فعال):</strong> حافظه تم (روشن/تیره)، نشست ورود و قابلیت‌های پایه سایت.</li>" +
            "<li><strong>تحلیلی (با رضایت):</strong> آمار استفاده ناشناس برای بهبود ابزارها.</li>" +
            "<li><strong>تبلیغاتی (با رضایت):</strong> شخصی‌سازی پیشنهادها و سنجش کمپین‌ها.</li></ul>" +
            "<h2>کنترل انتخاب شما</h2>" +
            "<p>از «تنظیمات کوکی» در پایین هر صفحه می‌توانید انتخاب‌های خود را در هر زمان تغییر دهید. هیچ اسکریپت تحلیلی یا تبلیغاتی پیش از رضایت شما بارگذاری نمی‌شود.</p>" +
            "<h2>وضعیت فعلی</h2>" +
            "<p>در حال حاضر هیچ سرویس تحلیلی یا تبلیغاتی شخص ثالثی روی سایت فعال نیست؛ اگر در آینده اضافه شود، فقط با رضایت قبلی روشن می‌شود.</p>"),
    ];

    public static async Task SeedAsync(IToolFormsDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var existing = await db.Set<StaticPage>().Select(p => p.Slug).ToListAsync(ct);
        var added = 0;
        foreach (var p in Pages)
        {
            if (existing.Contains(p.Slug, StringComparer.OrdinalIgnoreCase)) continue;
            db.Set<StaticPage>().Add(new StaticPage
            {
                Slug = p.Slug,
                TitleFa = p.TitleFa,
                TitleEn = p.TitleEn,
                BodyFa = p.BodyFa,
                BodyEn = "",
                SortOrder = p.SortOrder,
            });
            added++;
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Seeded {Count} static content pages", added);
        }
    }
}
