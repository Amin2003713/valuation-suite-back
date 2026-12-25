using System.Globalization;
using System.Text;
using System.Text.Json;
using Application.Interfaces;
using Application.Interfaces.Base;
using Application.Tools;
using Domain.Content;
using Domain.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace RequestHandlers.Tools;

/// <summary>
///     Server-side PDF report for one stored tool run. Built with QuestPDF (no
///     browser printing): cover, admin-customizable page header/footer (SiteTexts
///     group "report"), table of contents, questions + answers, simple analytics
///     for every user and advanced analytics for entitled users / staff.
///     Generated files are stored on disk keyed by submission id so admins and
///     advisers can download the exact report later.
/// </summary>
public sealed class SubmissionPdfService(
    IToolQuestionQueries questions,
    IToolContentQueries content,
    IQueryRepository<SiteText> siteTexts,
    IQueryRepository<ToolForm> toolForms,
    ILogger<SubmissionPdfService> logger,
    IConfiguration configuration)
{
    private const string DefaultCoverTitle = "گزارش ارزیابی و ارزش‌گذاری";
    private const string DefaultCoverSubtitle = "خروجی خودکار سامانه ارزیابی و ارزش‌گذاری";
    private const string DefaultHeaderText = "سامانه ارزیابی و ارزش‌گذاری";
    private const string DefaultFooterText = "این گزارش به‌صورت خودکار از روی پاسخ‌های ثبت‌شده تولید شده است.";

    private static readonly object FontGate = new();
    private static bool _fontsReady;

    private readonly string _storeDir = ResolveStoreDir(configuration);

    /// <summary>Report PDF for the submission, from disk when already stored, else built + stored.</summary>
    public async Task<byte[]> GetOrCreateAsync(ToolSubmissionRow row, bool includeAdvanced, CancellationToken ct)
    {
        var path = PathFor(row.Id, includeAdvanced);
        try
        {
            if (File.Exists(path)) return await File.ReadAllBytesAsync(path, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read stored PDF report {Path}", path);
        }

        var bytes = await BuildAsync(row, includeAdvanced, ct);
        try
        {
            Directory.CreateDirectory(_storeDir);
            await File.WriteAllBytesAsync(path, bytes, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not store PDF report {Path}", path);
        }

        return bytes;
    }

    /// <summary>Fire-and-forget style store after a run — never throws into the run path.</summary>
    public async Task TryStoreAsync(ToolSubmissionRow row, bool includeAdvanced, CancellationToken ct)
    {
        try
        {
            _ = await GetOrCreateAsync(row, includeAdvanced, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "PDF report generation failed for submission {SubmissionId}", row.Id);
        }
    }

    /// <summary>Path of the stored report for a submission (full = advanced analytics).</summary>
    public string PathFor(Guid submissionId, bool includeAdvanced) =>
        Path.Combine(_storeDir, $"{submissionId:N}{(includeAdvanced ? ".full" : ".simple")}.pdf");

    private static string ResolveStoreDir(IConfiguration configuration)
    {
        var configured = Environment.GetEnvironmentVariable("REPORTS_STORAGE_PATH");
        if (string.IsNullOrWhiteSpace(configured)) configured = configuration["Reports:StoragePath"];
        if (string.IsNullOrWhiteSpace(configured))
            configured = Path.Combine(AppContext.BaseDirectory, "stored-reports");
        return configured;
    }

    // ───────────────────────────── data loading ─────────────────────────────

    public async Task<byte[]> BuildAsync(ToolSubmissionRow row, bool includeAdvanced, CancellationToken ct)
    {
        EnsureFonts();

        var qs = await questions.ByTool(row.ToolCode).OrderBy(q => q.SortOrder).ToListAsync(ct);
        var locs = await content.ByTool(row.ToolCode)
            .Where(l => l.Language == "fa")
            .ToListAsync(ct);
        var locByQ = locs
            .Where(l => !string.IsNullOrEmpty(l.QuestionId))
            .GroupBy(l => l.QuestionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var tool = await toolForms.TableNoTracking
            .Where(t => t.ToolCode == row.ToolCode)
            .Select(t => new { t.Title, t.Description })
            .FirstOrDefaultAsync(ct);

        var siteRows = await siteTexts.TableNoTracking
            .Where(t => t.IsActive && t.GroupKey == "report")
            .Select(t => new { t.TextKey, t.TextFa, t.TextEn })
            .ToListAsync(ct);
        var brand = siteRows
            .GroupBy(t => t.TextKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string Brand(string key, string fallback)
        {
            if (!brand.TryGetValue(key, out var b)) return fallback;
            return string.IsNullOrWhiteSpace(b.TextFa) ? fallback : b.TextFa.Trim();
        }

        var coverTitle = Brand("report.cover.title", DefaultCoverTitle);
        var coverSubtitle = Brand("report.cover.subtitle", DefaultCoverSubtitle);
        var headerText = Brand("report.header.text", DefaultHeaderText);
        var footerText = Brand("report.footer.text", DefaultFooterText);
        var toolTitle = !string.IsNullOrWhiteSpace(tool?.Title) ? tool!.Title : (row.Name ?? row.ToolCode);

        // ── input: questions + answers ──
        List<Leaf> inputLeaves;
        try
        {
            using var inDoc = string.IsNullOrWhiteSpace(row.InputJson)
                ? JsonDocument.Parse("{}")
                : JsonDocument.Parse(row.InputJson);
            inputLeaves = FlattenLeaves(inDoc.RootElement);
        }
        catch (JsonException)
        {
            inputLeaves = [];
        }

        var remaining = inputLeaves
            .Where(l => !l.Path.Equals("lang", StringComparison.OrdinalIgnoreCase) &&
                        !l.Path.StartsWith("runFor", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var used = new HashSet<Leaf>();
        var qaGroups = new List<QaGroup>();
        var qNo = 0;
        foreach (var group in qs.GroupBy(q => q.SectionKey ?? string.Empty))
        {
            var groupTitle = group.FirstOrDefault()?.SectionTitle;
            if (string.IsNullOrWhiteSpace(groupTitle) && locByQ.TryGetValue(group.First().QuestionId, out var gl))
                groupTitle = gl.SectionTitle;

            var answers = new List<QaRow>();
            foreach (var q in group)
            {
                var match = remaining.FirstOrDefault(l =>
                    !used.Contains(l) && l.Name.Equals(q.QuestionId, StringComparison.OrdinalIgnoreCase));
                if (match is null) continue;
                used.Add(match);

                locByQ.TryGetValue(q.QuestionId, out var loc);
                var text = !string.IsNullOrWhiteSpace(loc?.Text) ? loc!.Text! : q.Text;
                var optionsJson = !string.IsNullOrWhiteSpace(loc?.OptionsJson) ? loc!.OptionsJson : q.OptionsJson;
                var answer = MapOption(match.Value, optionsJson);
                answers.Add(new QaRow(++qNo, text, answer));
            }

            if (answers.Count > 0)
                qaGroups.Add(new QaGroup(
                    string.IsNullOrWhiteSpace(groupTitle) ? "پرسش‌ها" : groupTitle!.Trim(), answers));
        }

        var extraInput = remaining.Where(l => !used.Contains(l)).ToList();

        // ── result JSON ──
        JsonDocument? resDoc = null;
        try
        {
            resDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(row.ResultJson) ? "{}" : row.ResultJson);
        }
        catch (JsonException)
        {
            resDoc = null;
        }

        var simpleRows = new List<(string K, string V)>();
        var advancedRows = new List<(string K, string V)>();
        var advancedTotal = 0;

        if (resDoc is not null)
        {
            var root = resDoc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
                        prop.Value.ValueKind != JsonValueKind.Array) continue;
                    if (prop.Value.ValueKind == JsonValueKind.Array &&
                        prop.Value.EnumerateArray().Any(x => x.ValueKind is JsonValueKind.Object or JsonValueKind.Array))
                        continue;
                    var value = FormatElement(prop.Value);
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    simpleRows.Add((MetricLabel(prop.Name), value));
                }
            }
            else if (root.ValueKind != JsonValueKind.Undefined)
            {
                simpleRows.Add(("نتیجه", FormatElement(root)));
            }

            var all = FlattenLeaves(root)
                .Where(l => !string.IsNullOrEmpty(l.Path))
                .ToList();
            advancedTotal = all.Count;
            advancedRows = all.Take(600).Select(l => (MetricLabel(l.Path), l.Value)).ToList();
        }

        var standard = ToolStandards.For(row.ToolCode);
        var chartAxes = resDoc is null ? new List<(string Label, double Value)>() : ExtractChartAxes(resDoc.RootElement);

        var toc = new List<string>
        {
            "اطلاعات کلی",
            "نمودارها",
            "پرسش‌ها و پاسخ‌ها",
            "تحلیل ساده نتیجه",
            includeAdvanced ? "تحلیل پیشرفته نتیجه" : "تحلیل پیشرفته (ویژه اشتراک Pro)",
        };
        if (standard is not null) toc.Add("استاندارد و روش");
        toc.Add("محدودیت‌ها");

        var created = row.CreatedAt == default
            ? DateTime.UtcNow
            : row.CreatedAt;
        var dateText = created.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
        var scoreText = row.OverallScore is { } sc
            ? sc.ToString("0.##", CultureInfo.InvariantCulture)
            : "—";

        // ─────────────────────────── compose document ───────────────────────────
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(38);
                page.PageColor(Colors.White);
                page.DefaultTextStyle(t => t.FontFamily("Vazirmatn").FontSize(10).FontColor("#1c1c1c"));
                page.ContentFromRightToLeft();

                page.Header().BorderBottom(1).BorderColor("#d9dde3").PaddingBottom(6).Row(h =>
                {
                    h.RelativeItem().Text(headerText).FontSize(9).FontColor("#555555");
                    h.ConstantItem(160).AlignLeft().Text(toolTitle).FontSize(9).FontColor("#555555");
                });

                page.Footer().BorderTop(1).BorderColor("#d9dde3").PaddingTop(6).Row(f =>
                {
                    f.RelativeItem().Text(footerText).FontSize(8).FontColor("#666666");
                    f.ConstantItem(80).AlignLeft()
                        .DefaultTextStyle(x => x.FontSize(8).FontColor("#666666"))
                        .Text(t =>
                        {
                            t.Span("صفحه ");
                            t.CurrentPageNumber();
                            t.Span(" / ");
                            t.TotalPages();
                        });
                });

                page.Content().Column(col =>
                {
                    // ── cover ──
                    col.Item().PaddingTop(90).AlignCenter().Text(coverTitle).FontSize(26).Bold().FontColor("#0f172a");
                    col.Item().PaddingTop(10).AlignCenter().Text(coverSubtitle).FontSize(12).FontColor("#475569");
                    col.Item().PaddingTop(56).AlignCenter().Text(toolTitle).FontSize(20).Bold();
                    if (!string.IsNullOrWhiteSpace(row.Name))
                        col.Item().PaddingTop(4).AlignCenter().Text(row.Name!).FontSize(11).FontColor("#475569");

                    col.Item().PaddingTop(48).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(1);
                            c.RelativeColumn(1.6f);
                        });
                        AddKv(table, "نام شرکت", string.IsNullOrWhiteSpace(row.CompanyName) ? "—" : row.CompanyName!);
                        AddKv(table, "حوزه فعالیت", string.IsNullOrWhiteSpace(row.Industry) ? "—" : row.Industry!);
                        AddKv(table, "ابزار / کد", $"{toolTitle} ({row.ToolCode})");
                        AddKv(table, "تاریخ اجرا", dateText);
                        AddKv(table, "امتیاز کل", scoreText);
                        AddKv(table, "شناسه نتیجه", row.Id.ToString());
                        AddKv(table, "سطح گزارش", includeAdvanced ? "کامل (تحلیل پیشرفته)" : "ساده");
                    });

                    if (row.OverallScore is { } coverScore && coverScore is >= 0 and <= 100)
                    {
                        col.Item().PaddingTop(18).AlignCenter().Width(88).Height(88).Svg(BuildDonutSvg(coverScore));
                        col.Item().PaddingTop(4).AlignCenter().Text($"امتیاز کل: {scoreText} از ۱۰۰").FontSize(10).Bold();
                    }

                    col.Item().PageBreak();

                    // ── table of contents ──
                    col.Item().PaddingBottom(8).Text("فهرست مطالب").FontSize(17).Bold().FontColor("#0f172a");
                    foreach (var (item, i) in toc.Select((t, i) => (t, i)))
                    {
                        col.Item().PaddingVertical(3).Row(r =>
                        {
                            r.ConstantItem(28).Text(Fa(i + 1) + ".").Bold();
                            r.RelativeItem().Text(item);
                        });
                    }
                    col.Item().PaddingTop(12).Text(
                        $"این گزارش شامل {Fa(toc.Count)} بخش است: مشخصات کلی، پرسش‌ها و پاسخ‌ها، تحلیل ساده" +
                        (includeAdvanced ? "، تحلیل پیشرفته" : "") +
                        (standard is not null ? "، استاندارد و روش" : "") + " و محدودیت‌ها.").FontSize(9).FontColor("#64748b");

                    col.Item().PageBreak();

                    // ── 1. general info ──
                    Heading(col, "اطلاعات کلی");
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(1.1f);
                            c.RelativeColumn(2.2f);
                        });
                        AddKv(table, "ابزار", toolTitle);
                        AddKv(table, "کد ابزار", row.ToolCode);
                        AddKv(table, "نام شرکت", string.IsNullOrWhiteSpace(row.CompanyName) ? "—" : row.CompanyName!);
                        AddKv(table, "حوزه فعالیت", string.IsNullOrWhiteSpace(row.Industry) ? "—" : row.Industry!);
                        AddKv(table, "تاریخ اجرا", dateText);
                        AddKv(table, "زبان اجرا", row.Language);
                        AddKv(table, "امتیاز کل", scoreText);
                        AddKv(table, "شناسه نتیجه", row.Id.ToString());
                        AddKv(table, "شناسه کاربر", row.UserId.ToString());
                        if (!string.IsNullOrWhiteSpace(tool?.Description))
                            AddKv(table, "توضیح ابزار", tool!.Description!);
                    });

                    // ── charts: radar + bars from real 0–100 result metrics ──
                    Heading(col, "نمودارها");
                    if (chartAxes.Count == 0)
                    {
                        col.Item().Text("برای این ابزار شاخص عددی قابل نمایش در نمودار ثبت نشده است.").FontColor("#64748b");
                    }
                    else
                    {
                        if (chartAxes.Count >= 3)
                        {
                            col.Item().PaddingBottom(4).Text("نمودار عنکبوتی شاخص‌ها (۰ تا ۱۰۰)").FontSize(10).Bold().FontColor("#334155");
                            col.Item().AlignCenter().Width(250).Height(250).Svg(BuildRadarSvg(chartAxes));
                        }
                        col.Item().PaddingTop(10).PaddingBottom(4).Text("نمودار میله‌ای شاخص‌ها (۰ تا ۱۰۰)").FontSize(10).Bold().FontColor("#334155");
                        foreach (var (label, value) in chartAxes.Take(14))
                        {
                            var v = Math.Clamp(value, 0, 100);
                            col.Item().PaddingVertical(2.5f).Row(r =>
                            {
                                r.ConstantItem(165).PaddingRight(6).Text(label).FontSize(8.5f);
                                r.RelativeItem().AlignMiddle().Row(bar =>
                                {
                                    bar.RelativeItem((float)Math.Max(1, v)).Height(9).Background("#4f46e5");
                                    bar.RelativeItem((float)Math.Max(1, 100 - v)).Height(9).Background("#e2e8f0");
                                });
                                r.ConstantItem(38).AlignLeft().Text(v.ToString("0.#", CultureInfo.InvariantCulture)).FontSize(8.5f).Bold();
                            });
                        }
                        if (chartAxes.Count > 14)
                            col.Item().PaddingTop(3).Text($"… و {Fa(chartAxes.Count - 14)} شاخص دیگر").FontSize(8).FontColor("#64748b");
                        if (chartAxes.Any(a => a.Label.Length > 0))
                        {
                            col.Item().PaddingTop(8).Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.RelativeColumn(2f);
                                    c.ConstantColumn(55);
                                });
                                HeaderCell(table, "شاخص");
                                HeaderCell(table, "امتیاز");
                                foreach (var (label, value) in chartAxes.Take(14))
                                {
                                    BodyCell(table, label);
                                    BodyCell(table, Math.Clamp(value, 0, 100).ToString("0.#", CultureInfo.InvariantCulture));
                                }
                            });
                        }
                    }

                    // ── 2. questions & answers ──
                    Heading(col, "پرسش‌ها و پاسخ‌ها");
                    if (qaGroups.Count == 0 && extraInput.Count == 0)
                    {
                        col.Item().Text("ورودی ثبت‌شده‌ای برای این اجرا ذخیره نشده است.").FontColor("#64748b");
                    }
                    foreach (var g in qaGroups)
                    {
                        col.Item().PaddingTop(8).PaddingBottom(4).Text(g.Title).FontSize(11).Bold().FontColor("#334155");
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                c.ConstantColumn(28);
                                c.RelativeColumn(2.2f);
                                c.RelativeColumn(1.5f);
                            });
                            HeaderCell(table, "#");
                            HeaderCell(table, "پرسش");
                            HeaderCell(table, "پاسخ");
                            foreach (var r in g.Rows)
                            {
                                BodyCell(table, Fa(r.No));
                                BodyCell(table, r.Question);
                                BodyCell(table, r.Answer);
                            }
                        });
                    }
                    if (extraInput.Count > 0)
                    {
                        col.Item().PaddingTop(10).PaddingBottom(4).Text(
                            qaGroups.Count == 0 ? "ورودی‌های ثبت‌شده" : "سایر ورودی‌ها").FontSize(11).Bold().FontColor("#334155");
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(1.2f);
                                c.RelativeColumn(2f);
                            });
                            HeaderCell(table, "فیلد");
                            HeaderCell(table, "مقدار");
                            foreach (var l in extraInput.Take(300))
                            {
                                BodyCell(table, l.Path);
                                BodyCell(table, string.IsNullOrEmpty(l.Value) ? "—" : l.Value);
                            }
                        });
                        if (extraInput.Count > 300)
                            col.Item().PaddingTop(4).Text($"… و {Fa(extraInput.Count - 300)} مورد دیگر").FontSize(8).FontColor("#64748b");
                    }

                    // ── 3. simple analytics (all users) ──
                    Heading(col, "تحلیل ساده نتیجه");
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(1.1f);
                            c.RelativeColumn(2.2f);
                        });
                        AddKv(table, "امتیاز کل", scoreText);
                        foreach (var (k, v) in simpleRows)
                            AddKv(table, k, v);
                        if (simpleRows.Count == 0)
                            AddKv(table, "خلاصه", "خروجی عددی سطح‌بالا در نتیجه این ابزار ثبت نشده است.");
                    });

                    // ── 4. advanced analytics ──
                    if (includeAdvanced)
                    {
                        Heading(col, "تحلیل پیشرفته نتیجه");
                        if (advancedRows.Count == 0)
                        {
                            col.Item().Text("جزئیات پیشرفته‌ای در نتیجه این ابزار ثبت نشده است.").FontColor("#64748b");
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.RelativeColumn(1.3f);
                                    c.RelativeColumn(2f);
                                });
                                HeaderCell(table, "شاخص / مسیر");
                                HeaderCell(table, "مقدار");
                                foreach (var (k, v) in advancedRows)
                                {
                                    BodyCell(table, k);
                                    BodyCell(table, string.IsNullOrEmpty(v) ? "—" : v);
                                }
                            });
                            if (advancedTotal > advancedRows.Count)
                                col.Item().PaddingTop(4).Text(
                                    $"نمایش {Fa(advancedRows.Count)} مورد از {Fa(advancedTotal)} شاخص؛ برای جزئیات کامل‌تر از خروجی صفحه نتیجه استفاده کنید.")
                                    .FontSize(8).FontColor("#64748b");
                        }
                    }
                    else
                    {
                        Heading(col, "تحلیل پیشرفته (ویژه اشتراک Pro)");
                        col.Item().Border(1).BorderColor("#f0d9a0").Background("#fff8e6").Padding(10).Text(
                            "تحلیل پیشرفته این ابزار (جزئیات کامل شاخص‌ها، روش‌ها و تحلیل‌های تکمیلی) برای مشترکان Pro " +
                            "یا خریداران بخش پیشرفته همین ابزار فعال است. نسخه ساده این گزارش برای همه کاربران ارائه می‌شود.")
                            .FontSize(9.5f);
                    }

                    // ── standard & methods ──
                    if (standard is not null)
                    {
                        Heading(col, "استاندارد و روش");
                        col.Item().PaddingBottom(4).Text(
                            standard.Standard + (standard.Version is null ? "" : $" ({standard.Version})"))
                            .FontSize(10).Bold();
                        if (standard.Methods.Length > 0)
                            col.Item().PaddingBottom(6).Text("روش‌های موتور: " + string.Join(" · ", standard.Methods))
                                .FontSize(9).FontColor("#475569");
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                c.RelativeColumn(1.2f);
                                c.RelativeColumn(0.8f);
                                c.RelativeColumn(2f);
                            });
                            HeaderCell(table, "عنصر استاندارد");
                            HeaderCell(table, "وضعیت");
                            HeaderCell(table, "توضیح");
                            foreach (var el in standard.Elements)
                            {
                                BodyCell(table, el.Name);
                                BodyCell(table, el.Status switch
                                {
                                    "InApp" => "پیاده‌سازی‌شده",
                                    "Partial" => "نسبی",
                                    _ => "پوشش‌داده‌نشده",
                                });
                                BodyCell(table, el.Note);
                            }
                        });
                    }

                    // ── limitations ──
                    Heading(col, "محدودیت‌ها");
                    col.Item().Border(1).BorderColor("#f0d9a0").Background("#fff8e6").Padding(10).Text(
                        "این گزارش خروجی خودکار موتور است. مفروضات از ورودی‌هایی است که کاربر ثبت کرده و " +
                        "جایگزین گزارش کارشناسی امضاشده یا نظر رسمی ارزیاب دارای مجوز نیست. " +
                        "برای استفاده به‌عنوان وثیقه یا سند رسمی، تأیید کارشناس مجاز لازم است.").FontSize(9.5f);
                    col.Item().PaddingTop(8).Text(
                        $"تولیدشده توسط سامانه ارزیابی و ارزش‌گذاری — {DateTime.UtcNow.ToString("yyyy/MM/dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}")
                        .FontSize(8).FontColor("#64748b");
                });
            });
        });

        using var ms = new MemoryStream();
        doc.GeneratePdf(ms);
        resDoc?.Dispose();
        return ms.ToArray();
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private static void EnsureFonts()
    {
        if (_fontsReady) return;
        lock (FontGate)
        {
            if (_fontsReady) return;
            QuestPDF.Settings.License = LicenseType.Community;
            var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            foreach (var name in new[] { "Vazirmatn-Regular.ttf", "Vazirmatn-Bold.ttf" })
            {
                var path = Path.Combine(dir, name);
                if (!File.Exists(path)) continue;
                using var stream = File.OpenRead(path);
                FontManager.RegisterFont(stream);
            }
            _fontsReady = true;
        }
    }

    private static void Heading(ColumnDescriptor col, string title) =>
        col.Item().PaddingTop(14).PaddingBottom(6).Text(title).FontSize(15).Bold().FontColor("#0f172a");

    private static void AddKv(TableDescriptor table, string key, string value)
    {
        table.Cell().Element(LabelCell).Text(key);
        table.Cell().Element(ValueCell).Text(string.IsNullOrWhiteSpace(value) ? "—" : value);
    }

    private static void HeaderCell(TableDescriptor table, string text) =>
        table.Cell().Element(HeadCell).Text(text).Bold();

    private static void BodyCell(TableDescriptor table, string text) =>
        table.Cell().Element(ValueCell).Text(string.IsNullOrWhiteSpace(text) ? "—" : text);

    private static IContainer LabelCell(IContainer c) =>
        c.Border(0.5f).BorderColor("#d9dde3").Background("#f8fafc").Padding(5);

    private static IContainer HeadCell(IContainer c) =>
        c.Border(0.5f).BorderColor("#d9dde3").Background("#eef2f7").Padding(5);

    private static IContainer ValueCell(IContainer c) =>
        c.Border(0.5f).BorderColor("#d9dde3").Padding(5);

    private sealed record Leaf(string Path, string Name, string Value);
    private sealed record QaRow(int No, string Question, string Answer);
    private sealed record QaGroup(string Title, List<QaRow> Rows);

    private static List<Leaf> FlattenLeaves(JsonElement root)
    {
        var list = new List<Leaf>();
        Walk(root, "", "", list, 0);
        return list;
    }

    private static void Walk(JsonElement el, string path, string name, List<Leaf> into, int depth)
    {
        if (depth > 10)
        {
            into.Add(new Leaf(path, name, "…"));
            return;
        }
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in el.EnumerateObject())
                {
                    var childPath = path.Length == 0 ? p.Name : $"{path}.{p.Name}";
                    Walk(p.Value, childPath, p.Name, into, depth + 1);
                }
                break;
            case JsonValueKind.Array:
                var items = el.EnumerateArray().ToList();
                if (items.Count == 0)
                {
                    into.Add(new Leaf(path, name, string.Empty));
                    break;
                }
                if (items.All(x => x.ValueKind is JsonValueKind.String or JsonValueKind.Number
                        or JsonValueKind.True or JsonValueKind.False))
                {
                    into.Add(new Leaf(path, name, string.Join("، ", items.Select(FormatElement))));
                    break;
                }
                for (var i = 0; i < items.Count; i++)
                    Walk(items[i], $"{path}[{i}]", name, into, depth + 1);
                break;
            default:
                into.Add(new Leaf(path, name, FormatElement(el)));
                break;
        }
    }

    private static string FormatElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonValueKind.Number => el.TryGetDouble(out var d)
            ? d.ToString("0.###", CultureInfo.InvariantCulture)
            : el.GetRawText(),
        JsonValueKind.True => "بله",
        JsonValueKind.False => "خیر",
        JsonValueKind.Null or JsonValueKind.Undefined => "—",
        JsonValueKind.Array => string.Join("، ", el.EnumerateArray().Select(FormatElement)),
        JsonValueKind.Object => el.GetRawText(),
        _ => el.GetRawText(),
    };

    /// <summary>Maps frontend result/input property names to readable Persian labels.</summary>
    private static readonly Dictionary<string, string> MetricLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["score"] = "امتیاز",
        ["scores"] = "امتیازها",
        ["overall"] = "امتیاز کل",
        ["overallScore"] = "امتیاز کل",
        ["total"] = "جمع کل",
        ["percent"] = "درصد",
        ["percentage"] = "درصد",
        ["level"] = "سطح",
        ["status"] = "وضعیت",
        ["band"] = "بازه",
        ["label"] = "برچسب",
        ["title"] = "عنوان",
        ["summary"] = "خلاصه",
        ["verdict"] = "نتیجه‌گیری",
        ["grade"] = "رده",
        ["category"] = "دسته",
        ["name"] = "نام",
        ["value"] = "مقدار",
        ["risk"] = "ریسک",
        ["riskLevel"] = "سطح ریسک",
        ["maturity"] = "بلوغ",
        ["readiness"] = "آمادگی",
        ["strengths"] = "نقاط قوت",
        ["weaknesses"] = "نقاط ضعف",
        ["recommendations"] = "توصیه‌ها",
        ["recommendation"] = "توصیه",
        ["notes"] = "یادداشت‌ها",
        ["key"] = "کلید",
        ["sections"] = "بخش‌ها",
        ["indicators"] = "شاخص‌ها",
        ["dimensions"] = "ابعاد",
        ["domains"] = "حوزه‌ها",
        ["rows"] = "ردیف‌ها",
        ["axes"] = "محورها",
        ["weight"] = "وزن",
        ["min"] = "کمینه",
        ["max"] = "بیشینه",
        ["avg"] = "میانگین",
        ["average"] = "میانگین",
        ["count"] = "تعداد",
        ["answered"] = "پاسخ‌داده‌شده",
        ["questionCount"] = "تعداد پرسش",
        ["description"] = "توضیح",
        ["message"] = "پیام",
        ["warning"] = "هشدار",
        ["warnings"] = "هشدارها",
    };

    private static string MetricLabel(string raw)
    {
        var parts = raw.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var last = parts.Length > 0 ? parts[^1] : raw;
        // strip array index: "sections[0]" → "sections"
        var bracket = last.IndexOf('[');
        if (bracket > 0) last = last[..bracket];
        if (MetricLabels.TryGetValue(last, out var label)) return $"{label} ({raw})";
        if (DomainLabels.TryGetValue(last, out var dlabel)) return dlabel;
        return raw;
    }

    /// <summary>Readable Persian names for the TOXICITY domain keys shown in charts.</summary>
    private static readonly Dictionary<string, string> DomainLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["D1"] = "رهبری و سرپرستی",
        ["D2"] = "امنیت روانی و ابراز نظر",
        ["D3"] = "انصاف، اعتماد و شفافیت",
        ["D4"] = "حجم کار، کنترل و بازیابی",
        ["D5"] = "احترام و رفتارهای منفی",
        ["D6"] = "رشد، قدردانی و تعلق",
        ["D7"] = "نقش، تغییر و امنیت شغلی",
        ["D8"] = "تعادل کار و زندگی و مرزها",
    };

    /// <summary>Persian label for a chart axis key.</summary>
    private static string LabelForAxis(string raw)
    {
        var t = raw.Trim();
        return DomainLabels.TryGetValue(t, out var d) ? d
            : MetricLabels.TryGetValue(t, out var m) ? m
            : t;
    }

    /// <summary>
    ///     Extracts honest 0–100 chart axes from a tool result JSON: the first
    ///     dimension array the result carries (domains/sections/indicators/rows/…),
    ///     scaled to 0–100 when the array is 0–1 or 0–10. Falls back to top-level
    ///     numeric fields between 0 and 100.
    /// </summary>
    private static List<(string Label, double Value)> ExtractChartAxes(JsonElement root)
    {
        var result = new List<(string Label, double Value)>();
        if (root.ValueKind != JsonValueKind.Object) return result;

        foreach (var arrayName in new[] { "domains", "sections", "indicators", "dimensions", "rows", "axes" })
        {
            if (!root.TryGetProperty(arrayName, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            var raw = new List<(string Label, double Value)>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string? label = null;
                foreach (var lk in new[] { "title", "label", "name", "key", "id" })
                {
                    if (!item.TryGetProperty(lk, out var lp)) continue;
                    if (lp.ValueKind == JsonValueKind.String)
                    {
                        label = lp.GetString();
                        break;
                    }
                }
                double? val = null;
                foreach (var vk in new[] { "score", "percent", "percentage", "value", "C" })
                {
                    if (!item.TryGetProperty(vk, out var vp)) continue;
                    if (vp.ValueKind == JsonValueKind.Number && vp.TryGetDouble(out var d))
                    {
                        val = d;
                        break;
                    }
                }
                if (val is null || double.IsNaN(val.Value) || double.IsInfinity(val.Value)) continue;
                raw.Add((string.IsNullOrWhiteSpace(label) ? arrayName : label!, val.Value));
            }
            if (raw.Count == 0) continue;
            var max = raw.Max(x => Math.Abs(x.Value));
            var factor = max <= 1.0 ? 100.0 : max <= 10.0 ? 10.0 : 1.0;
            result = raw
                .Select(x => (LabelForAxis(x.Label), Math.Clamp(x.Value * factor, 0, 100)))
                .ToList();
            if (result.Count > 0) break;
        }

        if (result.Count == 0)
        {
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDouble(out var d)) continue;
                if (d < 0 || d > 100) continue;
                result.Add((LabelForAxis(prop.Name), d));
                if (result.Count >= 10) break;
            }
        }

        return result;
    }

    private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Radar (spider) chart as pure-geometry SVG (no text; labels are rendered by QuestPDF).</summary>
    private static string BuildRadarSvg(IReadOnlyList<(string Label, double Value)> axes)
    {
        const double cx = 150, cy = 150, r = 110;
        var n = axes.Count;
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"300\" height=\"300\" viewBox=\"0 0 300 300\">");

        foreach (var frac in new[] { 0.25, 0.5, 0.75, 1.0 })
        {
            var pts = new List<string>();
            for (var i = 0; i < n; i++)
            {
                var a = -Math.PI / 2 + 2 * Math.PI * i / n;
                pts.Add($"{F(cx + Math.Cos(a) * r * frac)},{F(cy + Math.Sin(a) * r * frac)}");
            }
            sb.Append($"<polygon points=\"{string.Join(" ", pts)}\" fill=\"none\" stroke=\"#e2e8f0\" stroke-width=\"1\"/>");
        }

        for (var i = 0; i < n; i++)
        {
            var a = -Math.PI / 2 + 2 * Math.PI * i / n;
            sb.Append($"<line x1=\"{F(cx)}\" y1=\"{F(cy)}\" x2=\"{F(cx + Math.Cos(a) * r)}\" y2=\"{F(cy + Math.Sin(a) * r)}\" stroke=\"#e2e8f0\" stroke-width=\"1\"/>");
        }

        var dataPts = new List<string>();
        var dots = new List<string>();
        for (var i = 0; i < n; i++)
        {
            var a = -Math.PI / 2 + 2 * Math.PI * i / n;
            var v = Math.Clamp(axes[i].Value, 0, 100) / 100.0;
            var x = cx + Math.Cos(a) * r * v;
            var y = cy + Math.Sin(a) * r * v;
            dataPts.Add($"{F(x)},{F(y)}");
            dots.Add($"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"3\" fill=\"#4f46e5\"/>");
        }
        sb.Append($"<polygon points=\"{string.Join(" ", dataPts)}\" fill=\"#ddd6fe\" fill-opacity=\"0.75\" stroke=\"#4f46e5\" stroke-width=\"2\"/>");
        foreach (var d in dots) sb.Append(d);
        sb.Append("</svg>");
        return sb.ToString();
    }

    /// <summary>Donut gauge for the overall score (0–100) as SVG.</summary>
    private static string BuildDonutSvg(double percent)
    {
        const double r = 48;
        var c = 2 * Math.PI * r;
        var dash = c * Math.Clamp(percent, 0, 100) / 100.0;
        return "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"120\" height=\"120\" viewBox=\"0 0 120 120\">" +
               "<circle cx=\"60\" cy=\"60\" r=\"48\" fill=\"none\" stroke=\"#e2e8f0\" stroke-width=\"12\"/>" +
               $"<circle cx=\"60\" cy=\"60\" r=\"48\" fill=\"none\" stroke=\"#4f46e5\" stroke-width=\"12\" stroke-linecap=\"round\" stroke-dasharray=\"{F(dash)} {F(c)}\" transform=\"rotate(-90 60 60)\"/>" +
               "</svg>";
    }

    /// <summary>Replaces a choice value with its Persian option label when the catalog has one.</summary>
    private static string MapOption(string raw, string? optionsJson)
    {
        if (string.IsNullOrWhiteSpace(raw) || string.IsNullOrWhiteSpace(optionsJson)) return raw;
        try
        {
            using var doc = JsonDocument.Parse(optionsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return raw;
            foreach (var opt in doc.RootElement.EnumerateArray())
            {
                if (opt.ValueKind == JsonValueKind.String)
                {
                    var s = opt.GetString();
                    if (string.Equals(s, raw, StringComparison.OrdinalIgnoreCase)) return s!;
                    continue;
                }
                if (opt.ValueKind != JsonValueKind.Object) continue;
                var val = opt.TryGetProperty("value", out var v) ? v.ToString()
                    : opt.TryGetProperty("key", out var k) ? k.ToString() : null;
                var lab = opt.TryGetProperty("label", out var l) ? l.GetString()
                    : opt.TryGetProperty("text", out var t) ? t.GetString() : null;
                if (val is not null && string.Equals(val, raw, StringComparison.OrdinalIgnoreCase))
                    return string.IsNullOrWhiteSpace(lab) ? val : lab!;
            }
        }
        catch (JsonException)
        {
            /* ignore malformed option list */
        }
        return raw;
    }

    /// <summary>Persian digits for numbering inside the report.</summary>
    private static string Fa(int n) => n.ToString(CultureInfo.InvariantCulture)
        .Replace('0', '۰').Replace('1', '۱').Replace('2', '۲').Replace('3', '۳').Replace('4', '۴')
        .Replace('5', '۵').Replace('6', '۶').Replace('7', '۷').Replace('8', '۸').Replace('9', '۹');
}
