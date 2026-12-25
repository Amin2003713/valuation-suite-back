using System.Text.Json;
using Domain.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Application.Tools.Seeding;

/// <summary>Write-side persistence contract used by the tool-forms seeder.</summary>
public interface IToolFormsDbContext
{
    DbSet<TEntity> Set<TEntity>() where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds a runtime-typed entity (per-tool question/localization/submission rows).</summary>
    void AddEntity(object entity);

    /// <summary>Removes a runtime-typed entity (retired seed content).</summary>
    void RemoveEntity(object entity);
}

/// <summary>
///     Seeds one <see cref="ToolForm"/> per tool. The schema JSON is the *form definition*
///     the pure-UI client renders: defaults, field metadata and static reference tables.
///     Idempotent — existing tool codes are skipped.
/// </summary>
public static class ToolFormsSeeder
{
    /// <summary>Tool codes that are no longer part of the product.</summary>
    private static readonly string[] RetiredToolCodes = ["KNOWHOW"];

    /// <summary>Tool codes seeded in the valuation family (staff-only by default).</summary>
    public static readonly HashSet<string> ValuationCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "STARTUP-VAL", "KNOWHOW-PRO", "INTANGIBLE", "BRAND-VAL", "TRADEMARK-VAL",
        "PATENT-VAL", "PHARMA-IP", "IPSCORE", "PVI", "RNPV", "SOFT-VAL", "BINOMIAL",
    };

    public static string CategoryFor(string code) =>
        ValuationCodes.Contains(code) ? ToolCategories.Valuation : ToolCategories.Assessment;

    public static async Task SeedAsync(IToolFormsDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var existingRows = await db.Set<ToolForm>().ToListAsync(ct);
        var existing = existingRows.Select(t => t.ToolCode).ToList();

        var forms = Definitions().Where(d => !existing.Contains(d.Code)).ToList();

        foreach (var d in forms)
        {
            var (advanced, advice, route) = Pricing.For(d.Code);
            db.Set<ToolForm>().Add(ToolForm.Create(d.Code, d.Title, d.Description, d.Kind, d.Schema, d.Sort,
                advancedPriceToman: advanced, route: route, advicePriceToman: advice,
                category: CategoryFor(d.Code)));
        }

        /* Tools retired from the product: the catalog row is removed on startup so
         * the tool is no longer served by /api/tools. Historical submission rows
         * and their tables are left untouched. */
        var retired = existingRows.Where(t => RetiredToolCodes.Contains(t.ToolCode, StringComparer.OrdinalIgnoreCase)).ToList();
        if (retired.Count > 0) db.Set<ToolForm>().RemoveRange(retired);

        /* Renamed tool: existing installs keep the old seeded default title. Only
         * the exact old default is replaced, so an admin-edited title is safe. */
        var toxicity = existingRows.FirstOrDefault(t => t.ToolCode == "TOXICITY");
        var titleRenamed = false;
        if (toxicity is not null && toxicity.Title == "ارزیابی ریسک سمی‌بودن محیط کار")
        {
            toxicity.Title = "ارزیابی امنیت روانی محیط کار";
            titleRenamed = true;
        }
        /* Same guard for the description: only the exact old seeded default is
         * upgraded to the v0.2 eight-domain wording (admin edits are preserved). */
        if (toxicity is not null && toxicity.Description ==
            "پروفایل ریسک ۶ حوزه‌ای با ۳۰ گویه مستقل، شاخص‌های پیامد جداگانه و غربال تجربه رفتارهای منفی (پژوهش‌محور، اعتبارسنجی‌نشده)")
        {
            toxicity.Description =
                "پروفایل ریسک ۸ حوزه‌ای با ۴۰ گویه مستقل، شاخص‌های پیامد جداگانه، غربال تجربه رفتارهای منفی و نشانگر کیفیت پاسخ (پژوهش‌محور، اعتبارسنجی‌نشده)";
            titleRenamed = true;
        }

        /* Tool-level localization rows: one (language, "") row per tool in its own
         * <Tool>Localizations table, carrying the non-default language title/description
         * (fa lives in the ToolForm base columns). Idempotent — an existing row is
         * never overwritten (admins edit via the content API). */
        var allTools = existingRows.Select(t => t.ToolCode).Concat(forms.Select(f => f.Code)).Distinct();
        var filled = 0;
        foreach (var code in allTools)
        {
            if (!English.TryGetValue(code, out var en)) continue;
            if (!ToolRegistry.TryGetLocalization(code, out var locType)) continue;

            var rows = SetOf(db, locType).Cast<ToolLocalizationBase>();
            if (rows.Any(l => l.Language == "en" && l.QuestionId == ToolLocalizationBase.ToolLevelQuestionId))
                continue;

            var row = ToolRegistry.CreateLocalization(code, "en", ToolLocalizationBase.ToolLevelQuestionId);
            row.Title = en.Title;
            row.Description = en.Description;
            db.AddEntity(row);
            filled++;
        }

        if (forms.Count == 0 && filled == 0 && retired.Count == 0 && !titleRenamed)
        {
            logger.LogInformation("Tool forms seed already present, skipping");
            return;
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded {New} tool form definitions, {Filled} tool-info localization rows, retired {Retired} tools",
            forms.Count, filled, retired.Count);
    }

    /// <summary>Runtime-typed DbSet for a per-tool entity (seeders).</summary>
    private static IQueryable SetOf(IToolFormsDbContext db, Type type) =>
        (IQueryable)typeof(IToolFormsDbContext)
            .GetMethod(nameof(IToolFormsDbContext.Set))!
            .MakeGenericMethod(type)
            .Invoke(db, null)!;

    /// <summary>
    ///     English (non-default language) title/description per tool code. The fa
    ///     originals live in <see cref="Definitions"/> (base columns); this map is
    ///     the seed translation corpus — admins can edit any of it later at runtime.
    /// </summary>
    public static readonly Dictionary<string, (string Title, string? Description)> English = new()
    {
        ["IDEA-ASSESS"] = ("Idea Assessment", "Business idea potential assessment in 5 sections"),
        ["INNOV-READ"] = ("Innovation Readiness", "Innovation readiness assessment: 9 indicators scored 0–9"),
        ["IP-AUDIT"] = ("IP Audit", "Register your IP assets and compute their risk"),
        ["JOB-EVAL"] = ("Job Values Assessment", "Discover your core work values and the right job"),
        ["WIPO-DIAG"] = ("WIPO Diagnostics", "Intellectual property health check (WIPO)"),
        ["IPSCORE"] = ("IPscore — Patent Assessment", "Patent portfolio assessment (5 question groups + NPV)"),
        ["STARTUP-VAL"] = ("Startup Valuation", "9 valuation methods with stage weights"),
        ["BRAND-VAL"] = ("Brand Valuation", "RFR + Premium Profit + ICF + scenarios + Monte Carlo"),
        ["TRADEMARK-VAL"] = ("Trademark Valuation", "7 methods + Monte Carlo + weighted reconciliation"),
        ["PATENT-VAL"] = ("Patent Valuation (General)", "DCF + RFR + Black-Scholes + binomial + Monte Carlo"),
        ["PHARMA-IP"] = ("Pharma Patent Valuation", "The general patent engine with pharma defaults"),
        ["INTANGIBLE"] = ("Intangible Assets", "R&D + human capital + data assets + Monte Carlo"),
        ["ICON-SCORECARD"] = ("Trademark Valuation (Icon Scorecard)", "RFR + Premium + market + control scorecard + Monte Carlo range"),
        ["BINOMIAL"] = ("Research Real-Option (Binomial)", "Cox–Ross–Rubinstein binomial tree with American exercise"),
        ["SOFT-VAL"] = ("Software Valuation Framework", "6 valuation methods + WACC + Tornado + Monte Carlo"),
        ["RNPV"] = ("Risk-Adjusted NPV (rNPV)", "5 clinical stages + milestones + royalty rates and sales thresholds"),
        ["PVI"] = ("Patent Value Index (PVI)", "Patent quality score: 3 groups / 15 parameters / 37 indicators"),
        ["KNOWHOW-PRO"] = ("Know-How Valuation (Advanced)", "Reproduction/replacement + DCF + RFR + revenue surplus + market + weighted blend"),
        ["EXPORT-READ"] = ("Export Readiness", "11 domains / 66 questions with weights and improvement priorities"),
        ["DIGITAL-AI"] = ("Digital Maturity & AI Readiness", "24 general questions + 24 specialist indicators with red/amber alerts"),
        ["MATURITY"] = ("Organisation Maturity Assessment", "10 domains / 60 indicators with evidence weighting and critical gates"),
        ["STARTUP-ASSESS"] = ("Startup Assessment", "Multi-criteria startup assessment: 10 axes / 60 criteria with stages, critical-risk flags and evidence quality"),
        ["AMBIDEXTERITY"] = ("Organizational Ambidexterity Diagnostic", "5 sections / 15 questions: balance between exploitation and exploration"),
        ["HCA"] = ("HERDOK HCA - Human Capital Assessment & Intelligence", "9 dimensions / 45 subcriteria / 90 Yes-No questions + 18-item QuickCheck"),
        ["TOXICITY"] = ("Workplace Toxicity Risk Assessment", "8 risk domains / 40 research-informed items + separate outcome indicators, exposure screen and response-quality flag (not yet validated)"),
    };

    /// <summary>
    ///     Default monetization per tool (Toman): basics free everywhere; advanced
    ///     sections and adviser reviews are paid on every tool.
    /// </summary>
    public static class Pricing
    {
        private static readonly Dictionary<string, (long Advanced, long Advice, string Route)> Table = new()
        {
            ["IDEA-ASSESS"] = (120_000, 150_000, "idea-assessment"),
            ["INNOV-READ"] = (120_000, 150_000, "innovation-readiness"),
            ["IP-AUDIT"] = (150_000, 200_000, "ip-audit"),
            ["JOB-EVAL"] = (0, 120_000, "job-evaluation"),          // fully free, advice only
            ["WIPO-DIAG"] = (120_000, 150_000, "wipo-diagnostics"),
            ["IPSCORE"] = (150_000, 200_000, "patent-valuation"),
            // PATENT-SEARCH intentionally removed from the product.
            ["STARTUP-VAL"] = (120_000, 250_000, "startup-valuation"),
            ["BRAND-VAL"] = (150_000, 300_000, "brand-valuation"),
            ["TRADEMARK-VAL"] = (120_000, 250_000, "trademark-valuation"),
            ["PATENT-VAL"] = (150_000, 250_000, "general-ip-valuation"),
            ["PHARMA-IP"] = (120_000, 300_000, "pharma-ip-valuation"),
            ["INTANGIBLE"] = (100_000, 250_000, "intangible-assets"),
            ["ICON-SCORECARD"] = (120_000, 250_000, "icon-scorecard"),
            // Search runs client-side (Lens.org); the row exists so the run is
            // persisted as a submission and the paid adviser chat is offered.
            ["PATENT-SEARCH"] = (0, 200_000, "patent-search"),
            // ── 2026 batch: fully free tools (client logic ported 1:1 to the backend).
            // Advanced = 0 keeps every section visible — the tools have no paid tier.
            ["BINOMIAL"] = (0, 150_000, "binomial-research-valuation"),
            ["SOFT-VAL"] = (0, 250_000, "software-valuation-framework"),
            ["RNPV"] = (0, 200_000, "rnpv-calculator"),
            ["PVI"] = (0, 150_000, "patent-value-index"),
            ["KNOWHOW-PRO"] = (0, 250_000, "knowhow-valuation-pro"),
            ["EXPORT-READ"] = (0, 150_000, "export-readiness"),
            ["DIGITAL-AI"] = (0, 150_000, "digital-ai-readiness"),
            ["MATURITY"] = (0, 150_000, "maturity-assessment"),
            ["STARTUP-ASSESS"] = (0, 150_000, "startup-assessment"),
            ["AMBIDEXTERITY"] = (0, 150_000, "organizational-ambidexterity"),
            ["HCA"] = (0, 150_000, "human-capital-assessment"),
            ["TOXICITY"] = (0, 150_000, "workplace-toxicity-assessment"),
        };

        public static (long Advanced, long Advice, string Route) For(string code) =>
            Table.TryGetValue(code, out var v) ? v : (0, 150_000, string.Empty);
    }

    private static string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    private static (string Code, string Title, string? Description, ToolKind Kind, string Schema, int Sort)[] Definitions() =>
    [
        // ─────────────────────────── Question tools ───────────────────────────
        ("IDEA-ASSESS", "ایده‌سنج", "ارزیابی پتانسیل ایده کسب‌وکار در ۵ بخش", ToolKind.Assessment,
            Json(new
            {
                sections = new object[]
                {
                    new { key = "innovation", title = "نوآوری", maxScore = 25, questions = new[] { "innovation_q1", "innovation_q2", "innovation_q3", "innovation_q4", "innovation_q5" } },
                    new { key = "team", title = "تیم", maxScore = 30, questions = new[] { "team_q1", "team_q2", "team_q3", "team_q4", "team_q5", "team_q6" } },
                    new { key = "technology", title = "فناوری", maxScore = 30, questions = new[] { "technology_q1", "technology_q2", "technology_q3", "technology_q4", "technology_q5", "technology_q6" } },
                    new { key = "market", title = "بازار", maxScore = 25, questions = new[] { "market_q1", "market_q2", "market_q3", "market_q4", "market_q5" } },
                    new { key = "financial", title = "مالی", maxScore = 25, questions = new[] { "financial_q1", "financial_q2", "financial_q3", "financial_q4", "financial_q5" } },
                },
                questions = IdeaQuestions(),
                scale = new[] { 1, 2, 3, 4, 5 },
                maxTotal = 135,
            }), 1),

        ("INNOV-READ", "Innovation Readiness", "سنجش آمادگی نوآوری در ۹ شاخص (مقیاس ۰ تا ۹)", ToolKind.Assessment,
            Json(new
            {
                indicators = new object[]
                {
                    new { key = "crl", code = "CRL", color = "#2563eb", title = "آمادگی مشتری" },
                    new { key = "trl", code = "TRL", color = "#7c3aed", title = "آمادگی فناوری" },
                    new { key = "brl", code = "BRL", color = "#db2777", title = "آمادگی کسب‌وکار" },
                    new { key = "iprl", code = "IPRL", color = "#0891b2", title = "آمادگی مالکیت فکری" },
                    new { key = "tmrl", code = "TmRL", color = "#16a34a", title = "آمادگی تیم" },
                    new { key = "frl", code = "FRL", color = "#ea580c", title = "آمادگی تأمین مالی" },
                    new { key = "lrl", code = "LRL", color = "#9333ea", title = "آمادگی قانونی" },
                    new { key = "scrl", code = "SCRL", color = "#ca8a04", title = "آمادگی اجتماعی" },
                    new { key = "srl", code = "SRL", color = "#0f766e", title = "آمادگی پایداری" },
                },
                scale = 9,
                questionsPerLevel = 3,
            }), 2),

        ("IP-AUDIT", "بازرسی مالکیت فکری (IP Audit)", "ثبت دارایی‌های IP و محاسبه ریسک", ToolKind.Assessment,
            Json(new
            {
                jurisdictions = new[] { "ایران", "PCT", "آمریکا", "اروپا", "چین", "امارات", "عمان", "سایر" },
                riskScores = new[] { new { val = 0, label = "۰ - بهینه / شفاف" }, new { val = 1, label = "۱ - مشکل جزئی" }, new { val = 2, label = "۲ - شناسایی خلأ" }, new { val = 3, label = "۳ - ریسک مهم" }, new { val = 4, label = "۴ - نقص جدی" }, new { val = 5, label = "۵ - خطر بحرانی" } },
                riskWeights = new { r_ownership = 0.30, r_protection = 0.25, r_infringement = 0.20, r_compliance = 0.15, r_impact = 0.10 },
                categories = new[] { "trademarks", "copyrights", "patents", "domains", "contracts", "actions" },
            }), 3),

        ("JOB-EVAL", "ارزیابی ارزش‌های شغلی", "کشف ارزش‌های کاری و شغل مناسب", ToolKind.Assessment,
            Json(new
            {
                values = new object[]
                {
                    new { id = 1, title = "آزادی", tags = new[] { "creative", "autonomy" }, desc = "استقلال در تصمیم‌گیری" },
                    new { id = 2, title = "امنیت", tags = new[] { "stability", "structure" }, desc = "ثبات و عدم ریسک" },
                    new { id = 3, title = "موفقیت", tags = new[] { "achievement", "leadership" }, desc = "دستیابی به اهداف" },
                    new { id = 4, title = "لذت", tags = new[] { "hedonism", "creative" }, desc = "شادی و لذت بردن" },
                    new { id = 5, title = "خلاقیت", tags = new[] { "creative", "autonomy" }, desc = "ایده‌پردازی و نوآوری" },
                    new { id = 6, title = "همدلی", tags = new[] { "social", "people" }, desc = "درک احساسات دیگران" },
                    new { id = 7, title = "احترام", tags = new[] { "social", "ethics" }, desc = "احترام متقابل" },
                    new { id = 8, title = "قدرت", tags = new[] { "leadership", "achievement" }, desc = "تاثیرگذاری و کنترل" },
                    new { id = 9, title = "تعلق", tags = new[] { "social", "stability" }, desc = "عضویت در گروه" },
                    new { id = 10, title = "معنویت", tags = new[] { "intellectual", "ethics" }, desc = "ارتباط با معنا" },
                    new { id = 11, title = "شجاعت", tags = new[] { "autonomy", "leadership" }, desc = "ریسک‌پذیری" },
                    new { id = 12, title = "دانش", tags = new[] { "intellectual", "structure" }, desc = "یادگیری مداوم" },
                    new { id = 13, title = "زیبایی", tags = new[] { "creative", "hedonism" }, desc = "قدردانی از ظرافت‌ها" },
                    new { id = 14, title = "عدالت", tags = new[] { "ethics", "social" }, desc = "انصاف و برابری" },
                    new { id = 15, title = "سلامتی", tags = new[] { "stability", "hedonism" }, desc = "تندرستی" },
                    new { id = 16, title = "صداقت", tags = new[] { "ethics", "structure" }, desc = "راستگویی" },
                },
            }), 4),

        ("WIPO-DIAG", "WIPO Diagnostics", "ارزیابی وضعیت مالکیت فکری (WIPO)", ToolKind.Assessment,
            Json(new { sections = new[] { "trademark", "confidential", "designs", "inventive", "employment", "website" } }), 5),

        ("IPSCORE", "IPscore — ارزیابی اختراعات", "ارزیابی پورتفوی پتنت (۵ دسته سوال + NPV)", ToolKind.Assessment,
            Json(new
            {
                scoreOptions = new[] { new { val = 1, text = "۱ - بسیار ضعیف / نامناسب" }, new { val = 2, text = "۲ - ضعیف" }, new { val = 3, text = "۳ - متوسط" }, new { val = 4, text = "۴ - خوب" }, new { val = 5, text = "۵ - بسیار عالی / قوی" } },
                groups = new[] { new { key = "A", count = 8 }, new { key = "B", count = 9 }, new { key = "C", count = 9 }, new { key = "D", count = 6 }, new { key = "E", count = 8 } },
            }), 6),

        // ─────────────────────────── Calculators ───────────────────────────
        ("STARTUP-VAL", "ارزش‌گذاری استارتاپ", "۹ روش ارزش‌گذاری با وزن مرحله‌ای", ToolKind.Calculator,
            Json(new
            {
                currency = "میلیارد تومان",
                stages = new[] { "Pre-Seed", "Seed", "Series A", "Series B+" },
                defaults = new
                {
                    rev0 = 20, growth = 0.6, ebitdaMargin = 0.15, fcfConv = 0.8, wacc = 0.35,
                    ltGrowth = 0.10, capitalNeeded = 30, irr = 0.5, yearsToExit = 5, exitMultiple = 4,
                    compAvgValue = 80, revMultipleIndustry = 4, ebitdaMultipleIndustry = 12,
                    riskFreeRate = 0.22, beta = 1.2, equityRiskPremium = 0.08, sizePremium = 0.03, specificRiskPremium = 0.02,
                },
            }), 10),

        ("BRAND-VAL", "ارزش‌گذاری برند", "RFR + Premium Profit + ICF + سناریو + مونت‌کارلو", ToolKind.Calculator,
            Json(new
            {
                currency = "میلیارد تومان",
                industries = new object[]
                {
                    new { name = "مواد غذایی و نوشیدنی", low = 0.02, baseRoyalty = 0.05, high = 0.08 },
                    new { name = "پوشاک و مد", low = 0.03, baseRoyalty = 0.07, high = 0.12 },
                    new { name = "لوازم آرایشی و بهداشتی", low = 0.03, baseRoyalty = 0.06, high = 0.10 },
                    new { name = "دارویی و سلامت مصرفی", low = 0.02, baseRoyalty = 0.05, high = 0.09 },
                    new { name = "نرم‌افزار و SaaS", low = 0.02, baseRoyalty = 0.05, high = 0.10 },
                    new { name = "خدمات مالی", low = 0.01, baseRoyalty = 0.04, high = 0.08 },
                    new { name = "هتل و گردشگری", low = 0.03, baseRoyalty = 0.06, high = 0.10 },
                    new { name = "خرده‌فروشی", low = 0.01, baseRoyalty = 0.04, high = 0.07 },
                    new { name = "لوازم خانگی", low = 0.02, baseRoyalty = 0.05, high = 0.08 },
                    new { name = "خودرو و قطعات", low = 0.01, baseRoyalty = 0.04, high = 0.08 },
                    new { name = "مصالح ساختمانی", low = 0.01, baseRoyalty = 0.03, high = 0.06 },
                    new { name = "فناوری و الکترونیک", low = 0.02, baseRoyalty = 0.05, high = 0.10 },
                    new { name = "کالای لوکس", low = 0.05, baseRoyalty = 0.10, high = 0.15 },
                    new { name = "خدمات حرفه‌ای", low = 0.01, baseRoyalty = 0.03, high = 0.07 },
                    new { name = "سایر / قابل تنظیم", low = 0.01, baseRoyalty = 0.05, high = 0.12 },
                },
                defaults = new { taxRate = 0.20, discountRate = 0.30, terminalGrowth = 0.05, legalWeight = 0.15, brandWeight = 0.85, noBrandFactor = 0.70, shock = 0.10 },
            }), 11),

        ("TRADEMARK-VAL", "ارزش‌گذاری علامت تجاری", "۷ روش + مونت‌کارلو + تلفیق وزنی", ToolKind.Calculator,
            Json(new
            {
                currency = "ریال",
                defaults = new { termYears = 10, growthRate = 0.2, taxRate = 0.2, discountRate = 0.25, royaltyRate = 0.02, attributionRate = 0.7, legalRisk = 1 },
            }), 12),

        ("PATENT-VAL", "ارزش‌گذاری پتنت (عمومی)", "DCF + RFR + Black-Scholes + دوجمله‌ای + مونت‌کارلو", ToolKind.Calculator,
            Json(new
            {
                currency = "میلیون تومان",
                sectors = new[] { "نرم‌افزار/فناوری اطلاعات", "دارو/بیوتکنولوژی", "الکترونیک/نیمه‌هادی", "خودرو", "کالاهای صنعتی/تجهیزات", "عمومی صنعتی/فناوری (میانه همه صنایع)" },
                defaults = new { trl = 7, remainingLife = 15, taxRate = 0.25, growthRate = 0.05, volatility = 0.4, riskFreeRate = 0.25, optionHorizon = 5, binomialSteps = 5 },
            }), 13),

        ("PHARMA-IP", "ارزش‌گذاری پتنت دارویی", "همان موتور پتنت عمومی با پیش‌فرض‌های دارویی", ToolKind.Calculator,
            Json(new
            {
                currency = "میلیون تومان",
                sectors = new[] { "دارو/بیوتکنولوژی" },
                defaults = new { trl = 6, remainingLife = 12, taxRate = 0.25, growthRate = 0.06, volatility = 0.55, riskFreeRate = 0.25, optionHorizon = 8, binomialSteps = 6 },
            }), 14),

        ("INTANGIBLE", "دارایی‌های نامشهود", "R&D + سرمایه انسانی + دارایی داده + مونت‌کارلو", ToolKind.Calculator,
            Json(new
            {
                currency = "میلیون تومان",
                defaults = new { discountRate = 0.30, ltGrowth = 0.05, taxRate = 0.20 },
            }), 15),

        ("ICON-SCORECARD", "ارزش‌گذاری علامت تجاری (Icon Scorecard)", "RFR + Premium + بازار + Scorecard کنترلی + دامنه Monte Carlo", ToolKind.Calculator,
            Json(new
            {
                currency = "ریال",
                defaults = new { baseRevenue = 100_000_000_000, growth = 0.2, royalty = 0.02, tax = 0.2, discount = 0.25, maintenance = 50_000_000, attribution = 0.7, legalRisk = 1, premiumRate = 0.05, margin = 0.6, marketRoyalty = 0.02, similarity = 0.8, geo = 1, legalFactor = 1, mcGrowthLow = 0.08, mcGrowthHigh = 0.35 },
            }), 17),

        // ─────────────────── 2026 batch: ported client-side tools ───────────────────
        ("BINOMIAL", "گزینه‌ای دوجمله‌ای پژوهش", "درخت دوجمله‌ای Cox–Ross–Rubinstein با اعمال آمریکایی", ToolKind.Calculator,
            Json(new { defaults = new { S0 = 8000, K = 3000, T = 8, sigma = 0.35, r = 0.04, n = 5 }, ranges = new { nMin = 2, nMax = 8 } }), 18),

        ("SOFT-VAL", "چارچوب ارزش‌گذاری نرم‌افزار", "۶ روش ارزش‌گذاری + WACC + Tornado + مونت‌کارلو", ToolKind.Calculator,
            Json(new
            {
                stages = new[] { "idea", "mvp", "growth", "scale", "mature" },
                industries = new[] { "enterprise", "fintech", "ecommerce", "health", "edtech", "media" },
                defaults = new { productType = "saas", industry = "enterprise", stage = "mvp", scenario = "l", roy_scenario = "l" },
            }), 19),

        ("RNPV", "ارزش خالص تعدیل‌شده ریسک (rNPV)", "۵ مرحله بالینی + مایلستون‌ها + رویالتی و آستانه‌های فروش", ToolKind.Calculator,
            Json(new { stages = 5, terms = new[] { "upfront", "m1", "m2", "m3", "m4", "m5", "royaltyRate", "peakSales", "discountRate", "th1", "sm1", "th2", "sm2" } }), 20),

        ("PVI", "شاخص ارزش پتنت (PVI)", "امتیاز کیفی پتنت: ۳ گروه / ۱۵ پارامتر / ۳۷ زیرشاخص", ToolKind.Assessment,
            Json(new { groups = 3, paramCount = 15, leaves = 37, scale = 10, bands = new[] { 80, 65, 50, 35 } }), 21),

        ("KNOWHOW-PRO", "ارزش‌گذاری دانش فنی (پیشرفته)", "بازتولید/جایگزینی + DCF + RFR + مازاد درآمد + بازار + تطبیق وزنی", ToolKind.Calculator,
            Json(new { currency = "ریال", scenarios = new[] { "pess", "likely", "opt" }, monteCarloRuns = 5000 }), 22),

        ("EXPORT-READ", "آمادگی صادراتی", "۱۱ حوزه / ۶۶ سؤال با وزن‌بندی و اولویت‌بندی بهبود", ToolKind.Assessment,
            Json(new { domains = 11, questionsPerDomain = 6, scale = 5 }), 23),

        ("DIGITAL-AI", "بلوغ دیجیتال و آمادگی AI", "۲۴ پرسش کلی + ۲۴ شاخص تخصصی با هشدار قرمز/زرد", ToolKind.Assessment,
            Json(new { sections = new[] { "D", "A" }, questions = 24, indicators = 24, coverageOk = 0.75 }), 24),

        ("MATURITY", "سنجش بلوغ و آمادگی سازمان", "۱۰ حوزه / ۶۰ شاخص با ضریب شواهد و گیت شروط حیاتی", ToolKind.Assessment,
            Json(new { domains = 10, questions = 60, evidenceOptions = new[] { "بدون مدرک", "مدرک محدود یا قدیمی", "مدرک معتبر و جاری" } }), 25),

        ("AMBIDEXTERITY", "ابزار تشخیصی دوسویی سازمانی", "۷ بخش و ۲۱ پرسش برای سنجش توازن بهره‌برداری و کاوش، با ماتریس SWOT و TOWS", ToolKind.Assessment,
            Json(new { sections = 7, questionsPerSection = 3, scale = 5, swot = true }), 27),

        ("HCA", "HERDOK HCA — ارزیابی سرمایه انسانی", "۹ بُعد، ۴۵ زیرمعیار، ۹۰ سؤال بله/خیر، QuickCheck ۱۸ سؤالی، ماتریس تطبیق استانداردها و پیشنهادهای هوشمند", ToolKind.Assessment,
            Json(new { dimensions = 9, subcriteria = 45, questions = 90, quickCheck = 18, scale = 5 }), 28),

        ("TOXICITY", "ارزیابی امنیت روانی محیط کار", "پروفایل ریسک ۸ حوزه‌ای با ۴۰ گویه مستقل، شاخص‌های پیامد جداگانه، غربال تجربه رفتارهای منفی و نشانگر کیفیت پاسخ (پژوهش‌محور، اعتبارسنجی‌نشده)", ToolKind.Assessment,
            Json(new
            {
                domains = 8,
                itemsPerDomain = 5,
                items = 40,
                scale = 5,
                minItemsPerDomain = 4,
                outcomes = 4,
                exposureActs = 5,
                configVersion = "toxicity-v0.1",
                claimStage = "research-informed",
            }), 29),

        ("STARTUP-ASSESS", "ارزیابی استارتاپ", "مدل ارزیابی چندمعیاره: ۱۰ محور، ۶۰ معیار با مرحله‌بندی، ریسک بحرانی و کیفیت شاهد", ToolKind.Assessment,
            Json(new
            {
                axes = 10,
                criteriaPerAxis = 6,
                criteriaTotal = 60,
                stageProfiles = new { idea = "پیش از محصول و مشتری", seed = "نمونه اولیه و پایلوت", growth = "فروش و مقیاس", manual = "وزن‌دهی دستی" },
                scales = new { criteriaScore = new[] { 0, 5 }, evidenceQuality = new[] { 0, 3 }, resultThresholds = new[] { 80, 65, 50 } },
            }), 26),
    ];

    private static object[] IdeaQuestions() =>
    [
        new { id = "innovation_q1", section = "innovation", title = "ایده شما چقدر در مقایسه با رقبا متمایز است؟" },
        new { id = "innovation_q2", section = "innovation", title = "راه حل ایده شما چقدر مشکل را بهبود می‌بخشد؟" },
        new { id = "innovation_q3", section = "innovation", title = "ایده شما چقدر از فناوری‌های جدید استفاده می‌کند؟" },
        new { id = "innovation_q4", section = "innovation", title = "ایده شما چقدر پتانسیل ایجاد بازار جدید دارد؟" },
        new { id = "innovation_q5", section = "innovation", title = "ایده شما چقدر قابل کپی‌برداری توسط رقبا است؟" },
        new { id = "team_q1", section = "team", title = "تجربه تیم شما در صنعت مرتبط چقدر است؟" },
        new { id = "team_q2", section = "team", title = "توانمندی‌های فنی تیم شما چقدر است؟" },
        new { id = "team_q3", section = "team", title = "چسبندگی تیم (Team Cohesion) چقدر است؟" },
        new { id = "team_q4", section = "team", title = "دسترسی تیم به مشاوران و متخصصان چقدر است؟" },
        new { id = "team_q5", section = "team", title = "تعهد تیم به موفقیت پروژه چقدر است؟" },
        new { id = "team_q6", section = "team", title = "تنوع تخصص‌ها در تیم چقدر است؟" },
        new { id = "technology_q1", section = "technology", title = "پیچیدگی فنی ایده شما چقدر است؟" },
        new { id = "technology_q2", section = "technology", title = "موانع فنی برای اجرای ایده چقدر است؟" },
        new { id = "technology_q3", section = "technology", title = "پایداری فناوری در بلندمدت چقدر است؟" },
        new { id = "technology_q4", section = "technology", title = "قابلیت توسعه‌پذیری فناوری چقدر است؟" },
        new { id = "technology_q5", section = "technology", title = "هزینه توسعه فناوری چقدر است؟" },
        new { id = "technology_q6", section = "technology", title = "امنیت و قابلیت اطمینان فناوری چقدر است؟" },
        new { id = "market_q1", section = "market", title = "اندازه بازار هدف چقدر است؟" },
        new { id = "market_q2", section = "market", title = "رشد بازار هدف چقدر است؟" },
        new { id = "market_q3", section = "market", title = "شدت نیاز مشتری به راه حل شما چقدر است؟" },
        new { id = "market_q4", section = "market", title = "توانایی پرداخت مشتریان چقدر است؟" },
        new { id = "market_q5", section = "market", title = "تکرارپذیری خرید مشتریان چقدر است؟" },
        new { id = "financial_q1", section = "financial", title = "پتانسیل سودآوری ایده شما چقدر است؟" },
        new { id = "financial_q2", section = "financial", title = "نرخ بازگشت سرمایه (ROI) چقدر است؟" },
        new { id = "financial_q3", section = "financial", title = "ریسک مالی پروژه چقدر است؟" },
        new { id = "financial_q4", section = "financial", title = "هزینه‌های ثابت و متغیر چقدر است؟" },
        new { id = "financial_q5", section = "financial", title = "پتانسیل سودآوری در بلندمدت چقدر است؟" },
    ];
}
