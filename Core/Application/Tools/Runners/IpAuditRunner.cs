using System.Globalization;
using System.Text.Json;

namespace Application.Tools.Runners;

/* ════════════════════════════════════════════════════════════════════
 * IP Audit — 1:1 port of Ipaudit2.html.
 *
 * The browser sends the whole register (asset rows + action tracker rows);
 * this runner returns every number the UI shows:
 *
 *   risk      = round((ownership*0.30 + protection*0.25 +
 *                      infringement*0.20 + compliance*0.15 +
 *                      impact*0.10) * 20)                → 0..100
 *   level     = score >= 70 high, >= 40 medium, else low
 *   priority  = round(score * (1 + impact/5), 1)
 *   expiry    = filingDate + 10y (trademarks)
 *               filingDate + 5y  (patents, Industrial Design)
 *               filingDate + 1y  (patents, Patent)
 *   dashboard = per-category count / rounded average risk / level,
 *               total assets, critical risks, pending actions
 *   suggestions = the standalone tool's deterministic action rules.
 *
 * Keep the exact weights, thresholds, +20 multiplier, year offsets and rule
 * strings — the client is not allowed to compute any of them.
 * ════════════════════════════════════════════════════════════════════ */

public sealed class IpAuditRunner : IToolRunner
{
    public string ToolCode => "IP-AUDIT";

    private static readonly string[] AssetCategories =
        ["trademarks", "copyrights", "patents", "domains", "contracts"];

    private static readonly (string Field, double Weight)[] RiskWeights =
    [
        ("r_ownership", 0.30),
        ("r_protection", 0.25),
        ("r_infringement", 0.20),
        ("r_compliance", 0.15),
        ("r_impact", 0.10),
    ];

    public ToolRunOutcome Run(JsonElement input)
    {
        var i = ToolInput.Bind<AuditInput>(input);
        var company = (i.Name ?? string.Empty).Trim();
        var actions = i.Actions ?? [];

        var items = (i.Items ?? []).Select(ToItemResult).ToList();
        var suggestions = BuildSuggestions(items, actions, company);

        var stats = AssetCategories
            .Select(cat => BuildCategoryStat(cat, items))
            .ToList();

        var totalAssets = stats.Sum(s => s.Count);
        var pendingActions = actions.Count(a =>
            !string.Equals(CanonField("actions", "status", Field(a, "status")), "Closed",
                StringComparison.Ordinal));

        var averageRisk = items.Count > 0
            ? Round1(items.Average(x => x.RiskScore))
            : 0;

        var distribution = stats
            .Select(s => new DistributionRow(
                s.Key,
                s.Count,
                totalAssets > 0
                    ? Math.Round((double)s.Count / totalAssets * 100, 1, MidpointRounding.AwayFromZero)
                    : 0))
            .ToList();

        var sections = stats
            .Select(s => new SectionRow(s.Key, s.AverageRisk))
            .ToList();

        var result = new AuditResult(
            items,
            stats,
            distribution,
            sections,
            new AuditSummary(
                totalAssets,
                items.Count(x => x.RiskLevel == "high" && AssetCategories.Contains(x.Category)),
                pendingActions,
                averageRisk),
            items.Count(x => x.RiskLevel == "high"),
            items.Count(x => x.RiskLevel == "medium"),
            items.Count(x => x.RiskLevel == "low"),
            averageRisk,
            suggestions);

        return new ToolRunOutcome(result, 100 - averageRisk, string.IsNullOrWhiteSpace(company) ? null : company);
    }

    /* ── Per-record risk / priority / expiry ─────────────────────────────── */

    private static AuditItemResult ToItemResult(AuditItem item)
    {
        var fields = item.Fields ?? [];
        var category = CanonCategory(item.Category);

        var impact = GetScore(fields, "r_impact");

        // HTML: Math.round((o*0.3 + p*0.25 + i*0.2 + c*0.15 + imp*0.1) * 20)
        var raw = RiskWeights.Sum(w => GetScore(fields, w.Field) * w.Weight);
        var score = Math.Round(raw * 20, 0, MidpointRounding.AwayFromZero);
        var level = RiskLevel(score);

        // HTML: (finalScore * (1 + impact/5)).toFixed(1)
        var priority = Math.Round(score * (1 + impact / 5.0), 1, MidpointRounding.AwayFromZero);

        var id = string.IsNullOrWhiteSpace(item.Id) ? Field(fields, "id") : item.Id;

        return new AuditItemResult(
            id,
            category,
            fields,
            score,
            level,
            priority,
            CalculateAutoExpiry(category, fields));
    }

    /// <summary>
    ///     Same term rules as the standalone tool: trademarks 10 years, a filed
    ///     patent 1 year, an industrial design 5 years. Any other type has no
    ///     auto expiry. Date overflow behaves like JS `setFullYear` (Feb 29 + 1y
    ///     becomes Mar 1, not Feb 28).
    /// </summary>
    private static string CalculateAutoExpiry(string category, Dictionary<string, JsonElement> fields)
    {
        var years = 0;
        if (category == "trademarks")
        {
            years = 10;
        }
        else if (category == "patents")
        {
            var type = CanonField(category, "type", Field(fields, "type"));
            if (type == "Industrial Design") years = 5;
            else if (type == "Patent") years = 1;
        }

        if (years == 0) return string.Empty;
        if (!TryParseDate(Field(fields, "filingDate"), out var filing)) return string.Empty;

        try
        {
            var target = new DateTime(filing.Year + years, filing.Month, 1)
                .AddDays(filing.Day - 1);
            return target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }

    private static bool TryParseDate(string raw, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        if (DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date))
            return true;

        return DateTime.TryParse(raw, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out date);
    }

    private static string RiskLevel(double score) =>
        score >= 70 ? "high" : score >= 40 ? "medium" : "low";

    /* ── Dashboard ───────────────────────────────────────────────────────── */

    private static CategoryStat BuildCategoryStat(string category, List<AuditItemResult> items)
    {
        var rows = items.Where(x => x.Category == category).ToList();
        var count = rows.Count;
        var average = count > 0
            ? Math.Round(rows.Average(x => x.RiskScore), 0, MidpointRounding.AwayFromZero)
            : 0;

        return new CategoryStat(
            category,
            count,
            average,
            RiskLevel(average),
            rows.Count(x => x.RiskLevel == "high"));
    }

    /* ── Action suggestions (the "Generate AI Suggestions" rules) ────────── */

    private static List<ActionSuggestion> BuildSuggestions(
        List<AuditItemResult> items,
        List<Dictionary<string, JsonElement>> existing,
        string company)
    {
        var suggestions = new List<ActionSuggestion>();

        void Add(string category, string issueEn, string issueFa, string risk,
            string actionEn, string actionFa)
        {
            // HTML dedupes on (category, issue) against the current action rows.
            var exists = existing.Any(a =>
                CanonCategory(Field(a, "category")) == CanonCategory(category) &&
                (Field(a, "issue") == issueEn || Field(a, "issue") == issueFa));

            if (exists) return;

            suggestions.Add(new ActionSuggestion(
                category, risk, issueFa, issueEn, actionFa, actionEn));
        }

        foreach (var item in items)
        {
            var f = item.Fields;
            var name = Field(f, "name");

            switch (item.Category)
            {
                case "trademarks":
                {
                    var status = CanonField("trademarks", "status", Field(f, "status"));
                    var owner = Field(f, "owner");
                    var jurisdiction = CanonField("trademarks", "jurisdiction", Field(f, "jurisdiction"));

                    if (status == "Unregistered")
                        Add("Trademarks",
                            $"Trademark '{name}' is unregistered.",
                            $"علامت تجاری '{name}' ثبت نشده است.",
                            "High",
                            "File for registration immediately.",
                            "درخواست ثبت فوراً انجام شود.");

                    if (!string.IsNullOrEmpty(owner) && owner != company)
                        Add("Trademarks",
                            $"Trademark '{name}' owner mismatch.",
                            $"مالکیت علامت '{name}' مغایرت دارد.",
                            "High",
                            "Transfer ownership to company.",
                            "مالکیت به شرکت منتقل شود.");

                    if (!string.IsNullOrEmpty(jurisdiction) && jurisdiction.Contains("Iran", StringComparison.Ordinal))
                        Add("Trademarks",
                            $"Trademark '{name}' is limited to Iran.",
                            $"علامت تجاری '{name}' محدود به ایران است.",
                            "Medium",
                            "Expand via Madrid System.",
                            "توسعه از طریق سیستم مادرید.");

                    break;
                }

                case "patents":
                {
                    var status = CanonField("patents", "status", Field(f, "status"));
                    var jurisdiction = CanonField("patents", "jurisdiction", Field(f, "jurisdiction"));

                    if (status == "Internal Only")
                        Add("Patents",
                            $"Patent '{name}' is internal only.",
                            $"پتنت '{name}' داخلی است.",
                            "Low",
                            "Evaluate for public filing.",
                            "برای ثبت عمومی ارزیابی شود.");

                    if (!string.IsNullOrEmpty(jurisdiction) && jurisdiction.Contains("Iran", StringComparison.Ordinal))
                        Add("Patents",
                            $"Patent '{name}' filed only in Iran.",
                            $"پتنت '{name}' فقط در ایران ثبت شده است.",
                            "High",
                            "File PCT application for protection.",
                            "برای حمایت درخواست PCT ثبت شود.");

                    if (!string.IsNullOrEmpty(jurisdiction) && jurisdiction.Contains("PCT", StringComparison.Ordinal))
                        Add("Patents",
                            $"PCT Patent '{name}' requires national phase entry.",
                            $"پتنت PCT '{name}' نیاز به ورود به فاز ملی دارد.",
                            "High",
                            "Enter national phase in target countries.",
                            "ورود به فاز ملی در کشورهای هدف.");

                    break;
                }

                case "domains":
                {
                    var owner = Field(f, "owner");
                    var mfa = CanonField("domains", "mfa", Field(f, "mfa"));

                    if (mfa == "No")
                        Add("Domains",
                            $"MFA disabled for {name}.",
                            $"احراز هویت دو مرحله‌ای برای {name} غیرفعال است.",
                            "Medium",
                            "Enable 2FA/MFA.",
                            "احراز هویت دو مرحله‌ای را فعال کنید.");

                    if (!string.IsNullOrEmpty(owner) && owner != company)
                        Add("Domains",
                            $"Domain {name} not owned by company.",
                            $"دامنه {name} متعلق به شرکت نیست.",
                            "High",
                            "Update registrant info.",
                            "اطلاعات ثبت‌کننده را بروزرسانی کنید.");

                    break;
                }

                case "contracts":
                {
                    var party = Field(f, "party");
                    var ipAssign = CanonField("contracts", "ipAssign", Field(f, "ipAssign"));

                    if (ipAssign == "No")
                        Add("Contracts",
                            $"Contract with {party} lacks IP assignment.",
                            $"قرارداد با {party} فاقد بند انتقال IP است.",
                            "High",
                            "Add IP Assignment clause.",
                            "بند انتقال IP را اضافه کنید.");

                    break;
                }
            }
        }

        return suggestions;
    }

    /* ── Tolerant JSON helpers / legacy value normalization ─────────────── */

    private static string Field(Dictionary<string, JsonElement>? fields, string key)
    {
        if (fields is null || !fields.TryGetValue(key, out var el)) return string.Empty;

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? string.Empty,
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    private static double GetScore(Dictionary<string, JsonElement>? fields, string key)
    {
        if (fields is null || !fields.TryGetValue(key, out var el)) return 0;

        if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return v;

        return 0;
    }

    private static string CanonCategory(string? raw)
    {
        var v = (raw ?? string.Empty).Trim();
        if (v.Length == 0) return string.Empty;

        return v.ToLowerInvariant() switch
        {
            "trademarks" or "trademark" or "نشان تجاری" or "نشان‌های تجاری" => "trademarks",
            "copyrights" or "copyright" or "کپی‌رایت" or "حق نشر" => "copyrights",
            "patents" or "patent" or "اختراع" or "اختراعات" => "patents",
            "domains" or "domain" or "دامنه" or "دامنه‌ها" => "domains",
            "contracts" or "contract" or "قرارداد" or "قراردادها" => "contracts",
            "actions" or "action" => "actions",
            _ => v.ToLowerInvariant(),
        };
    }

    /// <summary>
    ///     Canonical value for every field the rule engine reads. Persian values
    ///     come from the previous version of the page; English values are the
    ///     standalone tool's stored values. Pure normalization — no rule changes.
    /// </summary>
    private static string CanonField(string category, string field, string raw)
    {
        var v = raw.Trim();
        if (v.Length == 0) return v;

        if (field is "registered" or "assignment" or "nda" or "mfa" or "ipAssign" or "conf" or "stored")
            return v switch { "بله" => "Yes", "خیر" => "No", _ => v };

        if (field == "jurisdiction")
            return v switch
            {
                "ایران" => "Iran (ایران)",
                "آمریکا" => "USA (آمریکا)",
                "اروپا" => "Europe (اروپا)",
                "چین" => "China (چین)",
                "امارات" => "UAE (امارات)",
                "عمان" => "Oman (عمان)",
                "سایر" => "Other (سایر)",
                _ => v,
            };

        return (category, field) switch
        {
            ("trademarks", "status") => v switch
            {
                "ثبت‌شده" => "Registered",
                "در انتظار" => "Pending",
                "ثبت‌نشده" => "Unregistered",
                _ => v,
            },
            ("patents", "status") => v switch
            {
                "ثبت‌شده" => "Filed",
                "اعطاشده" => "Granted",
                "فقط داخلی" => "Internal Only",
                _ => v,
            },
            ("patents", "type") => v switch
            {
                "اختراع" => "Patent",
                "طرح صنعتی" => "Industrial Design",
                "موقت" => "Provisional",
                "اسرار تجاری" => "Trade Secret",
                _ => v,
            },
            ("actions", "status") => v switch
            {
                "باز" => "Open",
                "در حال انجام" => "In Progress",
                "بسته" => "Closed",
                _ => v,
            },
            ("actions", "risk") => v switch
            {
                "بالا" => "High",
                "متوسط" => "Medium",
                "پایین" => "Low",
                _ => v,
            },
            _ => v,
        };
    }

    private static double Round1(double v) =>
        Math.Round(v, 1, MidpointRounding.AwayFromZero);

    /* ── Input / output contracts ────────────────────────────────────────── */

    public sealed class AuditInput
    {
        public string? Name { get; set; }
        public string? Industry { get; set; }
        public List<AuditItem>? Items { get; set; }
        public List<Dictionary<string, JsonElement>>? Actions { get; set; }
    }

    public sealed class AuditItem
    {
        public string? Id { get; set; }
        public string Category { get; set; } = string.Empty;
        public Dictionary<string, JsonElement>? Fields { get; set; }
    }

    public sealed record AuditItemResult(
        string Id,
        string Category,
        Dictionary<string, JsonElement> Fields,
        double RiskScore,
        string RiskLevel,
        double Priority,
        string ExpiryDate);

    public sealed record CategoryStat(
        string Key,
        int Count,
        double AverageRisk,
        string RiskLevel,
        int CriticalCount);

    public sealed record DistributionRow(string Key, int Count, double Percent);

    public sealed record SectionRow(string Key, double Score);

    public sealed record AuditSummary(
        int TotalAssets,
        int CriticalIssues,
        int PendingActions,
        double AverageRisk);

    public sealed record ActionSuggestion(
        string Category,
        string Risk,
        string IssueFa,
        string IssueEn,
        string ActionFa,
        string ActionEn);

    public sealed record AuditResult(
        List<AuditItemResult> Items,
        List<CategoryStat> Categories,
        List<DistributionRow> Distribution,
        List<SectionRow> Sections,
        AuditSummary Summary,
        int HighCount,
        int MediumCount,
        int LowCount,
        double AverageRisk,
        List<ActionSuggestion> Suggestions);
}
