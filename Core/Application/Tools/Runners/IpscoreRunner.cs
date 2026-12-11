using System.Text.Json;

namespace Application.Tools.Runners;

/* ════════════════════════════════════════════════════════════════════
 * IPscore (patent-valuation) — ported from app/patent-valuation/data.ts.
 * Per patent: 5 categories (A legal 8q, B tech 9q, C market 9q, D finance 6q,
 * E strategy 8q) scored 1..5 → percent; NPV; opportunity/risk matrix quadrant.
 *
 * Only *submitted* innovations are scored: a patent row with no answers at all
 * is an empty slot of the 10-row workbook and is excluded from every per-patent
 * figure and from the portfolio aggregate. Answered partially → counted, with
 * the unanswered questions keeping the original neutral default (4) and the
 * gap visible through Coverage.
 * ════════════════════════════════════════════════════════════════════ */

public sealed class IpscoreRunner : IToolRunner
{
    private static readonly (string Prefix, int Count)[] Groups =
    [
        ("A", 8), ("B", 9), ("C", 9), ("D", 6), ("E", 8)
    ];

    public string ToolCode => "IPSCORE";

    public ToolRunOutcome Run(JsonElement input)
    {
        var i = ToolInput.Bind<IpscoreInput>(input);

        var filled = (i.Patents ?? []).Where(HasAnswers).ToList();

        var patents = filled.Select(p =>
        {
            var scores = new IpscoreScores(
                CalcGroup(p.Answers, "A", 8),
                CalcGroup(p.Answers, "B", 9),
                CalcGroup(p.Answers, "C", 9),
                CalcGroup(p.Answers, "D", 6),
                CalcGroup(p.Answers, "E", 8));

            var overall = (int)Math.Round((scores.Legal + scores.Tech + scores.Market + scores.Finance + scores.Strategy) / 5.0);
            var npv = CalculateNpv(p.Financials);
            var quadrant = GetQuadrant(scores);
            var finance = BuildFinance(p.Financials, npv);
            var coverage = BuildCoverage(p.Answers);
            var answerCount = p.Answers?.Count(a => a.Value >= 1) ?? 0;
            var recommendation = Recommend(quadrant, npv);

            return new IpscorePatentResult(
                p.Id, p.Title, p.AppNo, p.PatNo, scores, overall, npv, quadrant,
                finance, coverage, answerCount, recommendation);
        }).ToList();

        var portfolioAvg = patents.Count > 0 ? Math.Round(patents.Average(p => p.Overall), 1) : 0;
        var totalNpv = patents.Sum(p => p.Npv);

        var aggregate = BuildAggregate(patents, portfolioAvg, totalNpv);
        var result = new IpscoreResult(patents, portfolioAvg, totalNpv, aggregate);
        return new ToolRunOutcome(result, portfolioAvg, i.Name);
    }

    /// <summary>An innovation counts only if the user answered at least one question.</summary>
    private static bool HasAnswers(IpscorePatent p) =>
        p.Answers is { Count: > 0 } && p.Answers.Any(a => a.Value >= 1);

    private static int CalcGroup(Dictionary<string, double>? answers, string prefix, int count)
    {
        double sum = 0;
        for (var q = 1; q <= count; q++)
        {
            var v = 4.0; // unanswered default (matches original: || 4)
            if (answers is not null && answers.TryGetValue(prefix + q, out var stored) && stored >= 1)
                v = stored;
            sum += v;
        }
        return (int)Math.Round(sum / (count * 5.0) * 100);
    }

    private static IpscoreCategoryCoverage BuildCoverage(Dictionary<string, double>? answers)
    {
        int Count(string prefix, int n) =>
            answers is null ? 0 : Enumerable.Range(1, n).Count(q => answers.TryGetValue(prefix + q, out var v) && v >= 1);

        return new IpscoreCategoryCoverage(Count("A", 8), Count("B", 9), Count("C", 9), Count("D", 6), Count("E", 8));
    }

    private static long CalculateNpv(IpscoreFinancials? f)
    {
        if (f is null) return 0;
        var rate = f.Discount / 100.0;
        double npv = -f.Inv;
        for (var t = 1; t <= 5; t++) npv += f.Rev / Math.Pow(1 + rate, t);
        return (long)Math.Round(npv);
    }

    /// <summary>
    ///     Financial analytics around the IPscore inputs. Everything is derived from
    ///     the user's own figures: gross profit from turnover − direct − indirect,
    ///     the share of that profit attributable to the patented technology, the
    ///     payback on the initial investment and the discounted-cash-flow ROI.
    /// </summary>
    private static IpscoreFinance BuildFinance(IpscoreFinancials? f, long npv)
    {
        if (f is null)
            return new IpscoreFinance(0, 0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, null, null);

        var grossProfit = f.Turnover - f.Direct - f.Indirect;
        var grossMargin = f.Turnover > 0 ? grossProfit / f.Turnover * 100 : 0;
        var attributedProfit = grossProfit * (f.Share / 100.0);
        double? payback = attributedProfit > 0 && f.Inv > 0 ? Math.Round(f.Inv / attributedProfit, 2) : null;

        var rate = f.Discount / 100.0;
        double discountedRevenue = 0;
        for (var t = 1; t <= 5; t++) discountedRevenue += f.Rev / Math.Pow(1 + rate, t);
        double? roi = f.Inv > 0 ? Math.Round((discountedRevenue - f.Inv) / f.Inv * 100, 1) : null;

        return new IpscoreFinance(
            Math.Round(f.Inv, 2),
            Math.Round(f.Rev, 2),
            Math.Round(f.Discount, 2),
            Math.Round(f.Turnover, 2),
            Math.Round(f.Direct, 2),
            Math.Round(f.Indirect, 2),
            Math.Round(f.DepPeriod, 2),
            Math.Round(f.Share, 2),
            f.Area,
            Math.Round(grossProfit, 2),
            Math.Round(grossMargin, 1),
            Math.Round(attributedProfit, 2),
            Math.Round(discountedRevenue, 2),
            payback,
            roi);
    }

    private static IpscoreAggregate BuildAggregate(List<IpscorePatentResult> patents, double portfolioAvg, long totalNpv)
    {
        if (patents.Count == 0)
            return new IpscoreAggregate(0, 0, 0, new IpscoreScores(0, 0, 0, 0, 0),
                new IpscoreQuadrants(0, 0, 0, 0), 0, 0, 0, 0, 0, 0, 0, 0, null, null, null, null);

        int Avg(Func<IpscorePatentResult, int> pick) => (int)Math.Round(patents.Average(pick));
        double Sum(Func<IpscorePatentResult, double> pick) => Math.Round(patents.Sum(pick), 2);

        var totalQuestions = Groups.Sum(g => g.Count);
        var coveragePct = patents.Average(p =>
            (p.Coverage.A + p.Coverage.B + p.Coverage.C + p.Coverage.D + p.Coverage.E) / (double)totalQuestions * 100);

        var bestOverall = patents.MaxBy(p => p.Overall)!;
        var worstOverall = patents.MinBy(p => p.Overall)!;
        var bestNpv = patents.MaxBy(p => p.Npv)!;
        var worstNpv = patents.MinBy(p => p.Npv)!;

        return new IpscoreAggregate(
            patents.Count,
            portfolioAvg,
            totalNpv,
            new IpscoreScores(
                Avg(p => p.Scores.Legal),
                Avg(p => p.Scores.Tech),
                Avg(p => p.Scores.Market),
                Avg(p => p.Scores.Finance),
                Avg(p => p.Scores.Strategy)),
            new IpscoreQuadrants(
                patents.Count(p => p.Quadrant == "golden"),
                patents.Count(p => p.Quadrant == "risky"),
                patents.Count(p => p.Quadrant == "cheap"),
                patents.Count(p => p.Quadrant == "divest")),
            Sum(p => p.Finance.Investment),
            Sum(p => p.Finance.AnnualRevenue),
            Sum(p => p.Finance.Turnover),
            Sum(p => p.Finance.DirectCosts),
            Sum(p => p.Finance.IndirectCosts),
            Sum(p => p.Finance.GrossProfit),
            Sum(p => p.Finance.AttributedProfit),
            Math.Round(coveragePct, 1),
            bestOverall.Id,
            worstOverall.Id,
            bestNpv.Id,
            worstNpv.Id);
    }

    private static string GetQuadrant(IpscoreScores s)
    {
        var isHighOpp = s.Strategy >= 65 || s.Market >= 65;
        var isHighRisk = s.Legal < 60 || s.Finance < 60;
        if (isHighOpp && !isHighRisk) return "golden";
        if (isHighOpp && isHighRisk) return "risky";
        if (!isHighOpp && !isHighRisk) return "cheap";
        return "divest";
    }

    public sealed class IpscoreInput
    {
        public string? Name { get; set; }
        public List<IpscorePatent>? Patents { get; set; }
    }

    public sealed class IpscorePatent
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? AppNo { get; set; }
        public string? PatNo { get; set; }
        public Dictionary<string, double>? Answers { get; set; }
        public IpscoreFinancials? Financials { get; set; }
    }

    public sealed class IpscoreFinancials
    {
        public double Inv { get; set; }
        public double Rev { get; set; }
        public double Discount { get; set; }
        public double Turnover { get; set; }
        public double Direct { get; set; }
        public double Indirect { get; set; }
        public double DepPeriod { get; set; }
        public double Share { get; set; }
        public string? Area { get; set; }
    }

    public sealed record IpscoreScores(int Legal, int Tech, int Market, int Finance, int Strategy);

    public sealed record IpscoreCategoryCoverage(int A, int B, int C, int D, int E);

    public sealed record IpscoreFinance(
        double Investment,
        double AnnualRevenue,
        double DiscountRate,
        double Turnover,
        double DirectCosts,
        double IndirectCosts,
        double DepPeriod,
        double Share,
        string? Area,
        double GrossProfit,
        double GrossMargin,
        double AttributedProfit,
        double DiscountedRevenue,
        double? PaybackYears,
        double? Roi);

    /// <summary>
    ///     Portfolio decision for one patent, straight from the EPO IPscore
    ///     opportunity/risk matrix plus the financial forecast:
    ///     invest  — high opportunity, low risk and a positive NPV;
    ///     protect — high opportunity but the legal/finance side must be fixed first;
    ///     keep    — low opportunity but cheap to hold (maintain, do not grow);
    ///     license — the technology has value but owning the whole investment does not pay;
    ///     divest  — low opportunity, positive value: sell or out-license it;
    ///     abandon — low opportunity and negative NPV: stop paying renewals.
    /// </summary>
    private static string Recommend(string quadrant, long npv) => quadrant switch
    {
        "golden" => npv >= 0 ? "invest" : "license",
        "risky" => npv >= 0 ? "protect" : "license",
        "cheap" => npv >= 0 ? "keep" : "abandon",
        _ => npv >= 0 ? "divest" : "abandon",
    };

    public sealed record IpscorePatentResult(
        int Id, string Title, string? AppNo, string? PatNo, IpscoreScores Scores, int Overall, long Npv, string Quadrant,
        IpscoreFinance Finance, IpscoreCategoryCoverage Coverage, int AnswerCount, string Recommendation);

    public sealed record IpscoreQuadrants(int Golden, int Risky, int Cheap, int Divest);

    public sealed record IpscoreAggregate(
        int Assessed,
        double Average,
        long TotalNpv,
        IpscoreScores AverageScores,
        IpscoreQuadrants Quadrants,
        double TotalInvestment,
        double TotalAnnualRevenue,
        double TotalTurnover,
        double TotalDirect,
        double TotalIndirect,
        double TotalGrossProfit,
        double TotalAttributedProfit,
        double AverageCoverage,
        int? BestOverallId,
        int? WorstOverallId,
        int? BestNpvId,
        int? WorstNpvId);

    public sealed record IpscoreResult(
        List<IpscorePatentResult> Patents,
        double PortfolioAverage,
        long TotalNpv,
        IpscoreAggregate Aggregate);
}
