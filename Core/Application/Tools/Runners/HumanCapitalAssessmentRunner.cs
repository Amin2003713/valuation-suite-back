using System.Text.Json;
using Common.Exceptions;

namespace Application.Tools.Runners;

/* ════════════════════════════════════════════════════════════════════
 * HERDOK HCA — Human Capital Assessment & Intelligence.
 * Ported 1:1 from the standalone HCA workbook:
 *
 *   bank section  = round(yes / answered × 100)   when any bank question answered
 *                   else QuickCheck round(avg × 20) when any QuickCheck answered
 *   overall       = round(mean of non-null section scores)
 *   strengths     = score >= 70, sorted descending
 *   weaknesses    = score < 60, sorted ascending
 *   gaps          = three lowest non-null sections
 *   weak subs     = subcriteria answered but below 100%, lowest first, top two
 *   QuickCheck    = per-dimension round(avg × 20); total = round(mean of scored
 *                   dimensions); band = inclusive 0–19 / 20–39 / 40–59 /
 *                   60–74 / 75–89 / 90–100
 *
 * Question ids are fixed by the workbook:
 *   HCA-001…090 → ten per dimension, two per subcriterion (001–002 = D01.1, …)
 *   QC01…18     → two per dimension (QC01–02 = D01, …)
 * JavaScript Math.round semantics (half up) are reproduced explicitly.
 * ════════════════════════════════════════════════════════════════════ */
public sealed class HumanCapitalAssessmentRunner : IToolRunner
{
    public string ToolCode => "HCA";

    private static readonly string[] Dimensions =
        ["D01", "D02", "D03", "D04", "D05", "D06", "D07", "D08", "D09"];

    private static readonly (int Min, int Max)[] Bands =
        [(0, 19), (20, 39), (40, 59), (60, 74), (75, 89), (90, 100)];

    public ToolRunOutcome Run(JsonElement input)
    {
        var i = ToolInput.Bind<HcaInput>(input);
        var qcRaw = i.Qc ?? new Dictionary<string, double?>();
        var bankRaw = i.Bank ?? new Dictionary<string, string?>();

        // ── Normalise QuickCheck answers (QC01…QC18, 0–5) ──
        var qcByDim = new Dictionary<string, List<double>>();
        foreach (var d in Dimensions) qcByDim[d] = [];
        var qcAnswered = 0;
        for (var n = 1; n <= 18; n++)
        {
            var id = $"QC{n:D2}";
            if (!qcRaw.TryGetValue(id, out var value) || value is null) continue;
            if (value < 0 || value > 5)
                throw ValuationException.BadRequest(
                    $"پاسخ QuickCheck «{id}» باید بین ۰ تا ۵ باشد. (HCA)");
            qcByDim[Dimensions[(n - 1) / 2]].Add(value.Value);
            qcAnswered++;
        }

        // ── Normalise question-bank answers (HCA-001…HCA-090, yes/no) ──
        var bankAnswered = new Dictionary<string, int>();
        var bankYes = new Dictionary<string, int>();
        var subAnswered = new Dictionary<string, int>();
        var subYes = new Dictionary<string, int>();
        foreach (var d in Dimensions)
        {
            bankAnswered[d] = 0;
            bankYes[d] = 0;
        }

        for (var n = 1; n <= 90; n++)
        {
            var id = $"HCA-{n:D3}";
            if (!bankRaw.TryGetValue(id, out var raw) || raw is null) continue;

            var dim = Dimensions[(n - 1) / 10];
            var sub = $"{dim}.{((n - 1) % 10) / 2 + 1}";
            var isYes = string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase);

            bankAnswered[dim]++;
            if (isYes) bankYes[dim]++;
            subAnswered[sub] = subAnswered.GetValueOrDefault(sub) + 1;
            if (isYes) subYes[sub] = subYes.GetValueOrDefault(sub) + 1;
        }

        // ── Section scores: bank wins, QuickCheck is the fallback ──
        var sections = new List<HcaSection>();
        foreach (var dim in Dimensions)
        {
            int? score = null;
            string? source = null;
            var count = 0;

            if (bankAnswered[dim] > 0)
            {
                score = JsRound(bankYes[dim] / (double)bankAnswered[dim] * 100);
                source = "bank";
                count = bankAnswered[dim];
            }
            else if (qcByDim[dim].Count > 0)
            {
                score = JsRound(qcByDim[dim].Average() * 20);
                source = "qc";
                count = qcByDim[dim].Count;
            }

            sections.Add(new HcaSection(dim, score, source, count));
        }

        var scored = sections.Where(s => s.Score is not null).ToList();
        int? overall = scored.Count > 0 ? JsRound(scored.Average(s => (double)s.Score!.Value)) : null;

        var strengths = scored
            .Where(s => s.Score >= 70)
            .OrderByDescending(s => s.Score)
            .Select(s => new HcaScored(s.Key, s.Score!.Value))
            .ToArray();

        var weaknesses = scored
            .Where(s => s.Score < 60)
            .OrderBy(s => s.Score)
            .Select(s => new HcaScored(s.Key, s.Score!.Value))
            .ToArray();

        // ── Smart recommendations: three weakest dimensions + their weak subs ──
        var recommendations = scored
            .OrderBy(s => s.Score)
            .Take(3)
            .Select(s => new HcaRecommendation(s.Key, s.Score!.Value, WeakSubs(s.Key, subAnswered, subYes)))
            .ToArray();

        // ── QuickCheck summary (always from the 18 QuickCheck items only) ──
        var qcDims = Dimensions.Select(dim =>
        {
            int? score = qcByDim[dim].Count > 0 ? JsRound(qcByDim[dim].Average() * 20) : null;
            return new HcaScoredDims(dim, score);
        }).ToArray();

        var qcScored = qcDims.Where(d => d.Score is not null).ToList();
        int? qcTotal = qcScored.Count > 0 ? JsRound(qcScored.Average(d => (double)d.Score!.Value)) : null;
        int? qcBand = null;
        if (qcTotal is not null)
        {
            var band = Array.FindIndex(Bands, b => qcTotal >= b.Min && qcTotal <= b.Max);
            if (band >= 0) qcBand = band;
        }
        var qcGaps = qcScored
            .OrderBy(d => d.Score)
            .Take(3)
            .Select(d => new HcaScored(d.Key, d.Score!.Value))
            .ToArray();

        var quickCheck = new HcaQuickCheck(
            qcAnswered,
            qcTotal,
            qcBand,
            qcDims,
            qcGaps);

        var result = new HcaResult(
            sections.ToArray(),
            overall,
            scored.Count,
            sections.Count(s => s.Source == "bank"),
            sections.Count(s => s.Source == "qc"),
            strengths,
            weaknesses,
            recommendations,
            quickCheck);

        return new ToolRunOutcome(result, overall, i.Name);
    }

    private static HcaWeakSub[] WeakSubs(
        string dim,
        Dictionary<string, int> answered,
        Dictionary<string, int> yes)
    {
        var rows = new List<HcaWeakSub>();
        for (var s = 1; s <= 5; s++)
        {
            var code = $"{dim}.{s}";
            var count = answered.GetValueOrDefault(code);
            if (count == 0) continue;
            var rate = JsRound(yes.GetValueOrDefault(code) / (double)count * 100);
            if (rate < 100) rows.Add(new HcaWeakSub(code, rate));
        }

        // Stable sort by rate ascending, then the first two — source order on ties.
        return rows.OrderBy(r => r.Rate).Take(2).ToArray();
    }

    /// <summary>JavaScript Math.round for non-negative doubles (half rounds up).</summary>
    private static int JsRound(double x) => (int)Math.Floor(x + 0.5);

    public sealed class HcaInput
    {
        public string? Name { get; set; }
        public Dictionary<string, double?>? Qc { get; set; }
        public Dictionary<string, string?>? Bank { get; set; }
        public string? Lang { get; set; }
    }

    public sealed record HcaSection(string Key, int? Score, string? Source, int Count);
    public sealed record HcaScored(string Key, int Score);
    public sealed record HcaWeakSub(string Code, int Rate);
    public sealed record HcaRecommendation(string Key, int Score, HcaWeakSub[] WeakSubs);
    public sealed record HcaScoredDims(string Key, int? Score);
    public sealed record HcaQuickCheck(int Answered, int? Total, int? Band, HcaScoredDims[] Dimensions, HcaScored[] Gaps);
    public sealed record HcaResult(
        HcaSection[] Sections,
        int? Overall,
        int DimensionsWithData,
        int BankCount,
        int QcCount,
        HcaScored[] Strengths,
        HcaScored[] Weaknesses,
        HcaRecommendation[] Recommendations,
        HcaQuickCheck QuickCheck);
}
