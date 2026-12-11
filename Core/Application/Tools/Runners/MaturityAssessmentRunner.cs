using System.Text.Json;
using Application.Tools.Options;
using Common.Exceptions;
using Microsoft.Extensions.Options;

namespace Application.Tools.Runners;

/* ════════════════════════════════════════════════════════════════════
 * Technology/commercial readiness maturity — ported from app/maturity-assessment/logic.ts:
 *   coeff          = evidence: valid & current → 1 · limited/old → 0.75 · else 0.5
 *   adjusted       = score × coeff
 *   domainScore    = round(Σ adj / answered / 5 × 100)        (null when none answered)
 *   completion     = answered / 60                            (0–1)
 *   total          = round((Σ adj × domainWeight) / 30 × 100 × 10) / 10 — complete forms only
 *   critical gate  = any critical indicator with score < 3 → failed (checked after the waiting state)
 *   level          = gate, then 80 / 60 / 40
 * Domain weights, question→domain map, critical flags, specials and cutoffs
 * come from MaturityOptions (generated from the client's data.ts).
 * ════════════════════════════════════════════════════════════════════ */

public sealed class MaturityAssessmentRunner(IOptions<MaturityOptions> options) : IToolRunner
{
    public string ToolCode => "MATURITY";

    /* Verbatim source strings. */
    private const string NoData = "بدون داده";
    private const string AnalysisGood = "نقطه قوت";
    private const string AnalysisWeak = "نقطه ضعف";
    private const string AnalysisNeedsWork = "نیازمند بهبود";
    private const string WaitingComplete = "در انتظار تکمیل";
    private const string Incomplete = "ارزیابی ناقص";
    private const string CriticalFail = "دارای نقص بحرانی";
    private const string CriticalPass = "همه شروط قبول";
    private const string CondFailed = "آمادگی مشروط؛ رفع نقص حیاتی";
    private const string LevelMature = "بالغ و آماده توسعه";
    private const string LevelStructured = "ساختاریافته";
    private const string LevelDeveloping = "در حال توسعه";
    private const string LevelInitial = "مقدماتی و فردمحور";
    private const string PriorityHigh = "بالا";
    private const string PrioritySuggested = "پیشنهادی";
    private const string PriorityNotNow = "فعلاً ضروری نیست";

    public ToolRunOutcome Run(JsonElement input)
    {
        var i = ToolInput.Bind<MaturityInput>(input);
        var o = options.Value;

        var answers = i.Answers ?? new Dictionary<string, MaturityAnswerInput>();
        MaturityAnswerInput? A(int idx) => answers.TryGetValue(idx.ToString(), out var v) ? v : null;
        bool GoalActive(string key) =>
            i.Goals is not null && i.Goals.TryGetValue(key, out var v) && v == o.YesValue;

        double Coeff(string? evidence) =>
            evidence is not null && o.EvidenceCoefficients.TryGetValue(evidence, out var c)
                ? c
                : o.EvidenceDefaultCoefficient;

        double? Adj(int idx)
        {
            var a = A(idx);
            return a?.Score is null ? null : a.Score * Coeff(a.Evidence);
        }

        var entries = o.Questions.OrderBy(q => q.Index).ToArray();

        double? DomainScore(string key)
        {
            var qs = entries.Where(q => q.Domain == key).ToArray();
            var answered = qs.Select(q => Adj(q.Index)).Where(a => a is not null).ToArray();
            if (answered.Length == 0) return null;
            return Round(answered.Sum(a => a!.Value) / answered.Length / 5 * 100);
        }

        static string DomainAnalysis(double? score) =>
            score is null ? NoData : score >= 75 ? AnalysisGood : score < 50 ? AnalysisWeak : AnalysisNeedsWork;

        // ── Per domain ───────────────────────────────────────────────────────
        var domains = o.Domains.Select(d =>
        {
            var s = DomainScore(d.Key);
            return new MaturityDomainResult(d.Key, s, DomainAnalysis(s));
        }).ToArray();

        // ── Whole assessment ─────────────────────────────────────────────────
        var adjs = entries.Select(q => Adj(q.Index)).ToArray();
        var answeredCount = adjs.Count(a => a is not null);
        var completion = answeredCount / (double)o.TotalQuestions;

        double? total = null;
        if (completion >= 1)
        {
            double sum = 0;
            for (var k = 0; k < entries.Length; k++)
                sum += (adjs[k] ?? 0) * WeightOf(entries[k].Domain);
            total = Round(sum / o.DomainMaxRaw * 100 * 10) / 10;
        }

        double WeightOf(string domainKey) =>
            o.Domains.First(d => d.Key == domainKey).Weight;

        // Critical gate: waiting beats failed, exactly as the source's ordering.
        var criticalResults = entries
            .Where(q => q.Critical)
            .Select(q => A(q.Index)?.Score is null ? "wait" : A(q.Index)!.Score < o.CriticalThreshold ? "fail" : "pass")
            .ToArray();
        var criticalStatus = criticalResults.Contains("wait") ? WaitingComplete
            : criticalResults.Contains("fail") ? CriticalFail
            : CriticalPass;

        string level;
        if (completion == 0) level = WaitingComplete;
        else if (completion < 1) level = Incomplete;
        else if (criticalStatus == CriticalFail) level = CondFailed;
        else if (total >= 80) level = LevelMature;
        else if (total >= 60) level = LevelStructured;
        else if (total >= 40) level = LevelDeveloping;
        else level = LevelInitial;

        // ── Per question ─────────────────────────────────────────────────────
        var perQuestion = entries.Select((q, k) => new MaturityQuestionResult(
            q.Index, adjs[k],
            !q.Critical ? "-"
            : A(q.Index)?.Score is null ? "در انتظار"
            : A(q.Index)!.Score < o.CriticalThreshold ? "رد"
            : "قبول")).ToArray();

        // ── Specialist assessments ───────────────────────────────────────────
        var specials = o.Specials.Select(s =>
        {
            var status = DomainAnalysis(DomainScore(s.DomainKey));
            var priority = GoalActive(s.GoalKey) ? PriorityHigh
                : status is AnalysisWeak or AnalysisNeedsWork ? PrioritySuggested
                : PriorityNotNow;
            return new MaturitySpecialResult(status, priority);
        }).ToArray();

        // ── Analytics (mirrors app/maturity-assessment/logic.ts) ─────────────
        // When the form is incomplete the weighted total is null, so the level
        // is estimated from the answered domains instead of being withheld.
        double? estimate = total;
        if (estimate is null)
        {
            double s = 0, w = 0;
            foreach (var d in o.Domains)
            {
                var ds = DomainScore(d.Key);
                if (ds is null) continue;
                s += ds.Value * d.Weight;
                w += d.Weight;
            }
            if (w > 0) estimate = Round1(s / w);
        }

        var levelIndex = estimate is null ? 0
            : estimate >= o.Level3Max ? 4
            : estimate >= o.Level2Max ? 3
            : estimate >= o.Level1Max ? 2
            : 1;
        double? nextMin = levelIndex switch
        {
            4 => null,
            3 => o.Level3Max,
            2 => o.Level2Max,
            _ => estimate is null ? null : o.Level1Max,
        };

        var contributions = o.Domains.Select(d =>
        {
            var qs = entries.Where(q => q.Domain == d.Key).ToArray();
            double lost = 0;
            var answered = 0;
            foreach (var q in qs)
            {
                var a = A(q.Index);
                if (a?.Score is null) continue;
                answered++;
                lost += (5 - a.Score.Value * Coeff(a.Evidence)) * d.Weight / o.DomainMaxRaw * 100;
            }
            return new MaturityContribution(d.Key, DomainScore(d.Key), d.Weight, Round1(lost), answered, qs.Length);
        }).ToArray();

        MaturityInsight Insight(int idx, double adj) => new(
            idx, entries[idx].Domain, Round(adj * 10) / 10,
            Round1((5 - adj) * WeightOf(entries[idx].Domain) / o.DomainMaxRaw * 100),
            entries[idx].Critical);

        var gaps = entries
            .Select((q, k) => (q, adj: adjs[k]))
            .Where(x => x.adj is not null && x.adj < 3)
            .Select(x => Insight(x.q.Index, x.adj!.Value))
            .OrderByDescending(x => x.LostPoints).ThenBy(x => x.Adjusted)
            .Take(8).ToArray();

        var strengths = entries
            .Select((q, k) => (q, adj: adjs[k]))
            .Where(x => x.adj is not null && x.adj >= 4)
            .Select(x => Insight(x.q.Index, x.adj!.Value))
            .OrderByDescending(x => x.Adjusted)
            .Take(5).ToArray();

        var valid = 0; var limited = 0; var undocumented = 0;
        foreach (var q in entries)
        {
            var a = A(q.Index);
            if (a?.Score is null) continue;
            var c = Coeff(a.Evidence);
            if (c >= 1) valid++; else if (c >= 0.75) limited++; else undocumented++;
        }
        var answeredEvidence = valid + limited + undocumented;
        var evidenceQuality = answeredEvidence == 0 ? 0 : Round((double)valid / answeredEvidence * 100);

        var failedCriticals = entries
            .Where(q => q.Critical && A(q.Index)?.Score is not null && A(q.Index)!.Score < o.CriticalThreshold)
            .Select(q => q.Index).ToArray();
        var pendingCriticals = entries
            .Where(q => q.Critical && A(q.Index)?.Score is null)
            .Select(q => q.Index).ToArray();

        var goalReadiness = o.Specials.Select(s => new MaturityGoalReadiness(
            s.GoalKey, GoalActive(s.GoalKey), s.DomainKey, DomainScore(s.DomainKey))).ToArray();

        var analytics = new MaturityAnalytics(
            estimate, completion >= 1, levelIndex, nextMin, contributions, gaps, strengths,
            new MaturityEvidenceStats(answeredEvidence, valid, limited, undocumented, evidenceQuality),
            failedCriticals, pendingCriticals, goalReadiness);

        var result = new MaturityResult(
            domains, completion, total, criticalStatus, level, perQuestion, specials, analytics);
        return new ToolRunOutcome(result, total ?? 0, i.Name);
    }

    /** One decimal place, JS-style (half toward +∞ for positives). */
    private static double Round1(double x) => Math.Floor(x * 10 + 0.5) / 10;

    /** JS Math.round: half toward +∞. */
    private static double Round(double x) => Math.Floor(x + 0.5);

    public sealed class MaturityInput
    {
        public string? Name { get; set; }
        /** question idx (0-based, string key) → { score 0–5|null, evidence, notes }. */
        public Dictionary<string, MaturityAnswerInput>? Answers { get; set; }
        /** goal toggles: goal key → 'بله' / 'خیر'. */
        public Dictionary<string, string>? Goals { get; set; }
    }

    public sealed class MaturityAnswerInput
    {
        public double? Score { get; set; }
        public string? Evidence { get; set; }
        public string? Notes { get; set; }
    }

    public sealed record MaturityDomainResult(string Key, double? Score, string Analysis);

    public sealed record MaturityQuestionResult(int Id, double? Adj, string Verdict);

    public sealed record MaturitySpecialResult(string Status, string Priority);

    public sealed record MaturityContribution(
        string Key, double? Score, double Weight, double LostPoints, int Answered, int Total);

    public sealed record MaturityInsight(
        int Id, string DomainKey, double Adjusted, double LostPoints, bool Critical);

    public sealed record MaturityEvidenceStats(
        int Answered, int Valid, int Limited, int None, double Quality);

    public sealed record MaturityGoalReadiness(
        string GoalKey, bool Active, string DomainKey, double? Readiness);

    public sealed record MaturityAnalytics(
        double? Estimate, bool Complete, int LevelIndex, double? NextMin,
        MaturityContribution[] Contributions, MaturityInsight[] Gaps, MaturityInsight[] Strengths,
        MaturityEvidenceStats Evidence, int[] FailedCriticals, int[] PendingCriticals,
        MaturityGoalReadiness[] Goals);

    public sealed record MaturityResult(
        MaturityDomainResult[] Domains, double Completion, double? Total,
        string CriticalStatus, string Level, MaturityQuestionResult[] PerQuestion,
        MaturitySpecialResult[] Specials, MaturityAnalytics Analytics);
}
