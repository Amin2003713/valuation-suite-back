using System.Text.Json;
using Common.Exceptions;

namespace Application.Tools.Runners;

/* ════════════════════════════════════════════════════════════════════
 * Workplace Toxicity Risk Assessment — v0.1 hypothesis engine.
 *
 * Research-informed, NOT a validated instrument and NOT a diagnosis,
 * legal finding, or individual assessment. Independent items only: no
 * OCAI, COPSOQ III, NAQ-R, Edmondson, Gallup Q12, ISO or WHO text is
 * reproduced or scored here.
 *
 * Scoring (config toxicity-v0.2):
 *   raw answer 0..4 → itemScore = answer / 4 × 100
 *   risk_i          = reverse ? 100 − itemScore : itemScore
 *   domain D_d      = round(mean(risk_i over answered items), 1)
 *                     only when at least 4 of its 5 items are answered;
 *                     otherwise the domain is not calculable.
 *   overall index   = round(mean(D_1..D_8), 1) only when all eight domains
 *                     are calculable; otherwise overall is not reported.
 *   bands           = <30 low · <50 moderate · <70 elevated · else high
 *                     (provisional product hypotheses, not validated cut-offs)
 *   data quality    = straight-lining flag when ≥20 risk items are answered with
 *                     a single response option (careless-response check, Meade &
 *                     Craig 2012); it never changes the score, only adds a note.
 *
 * Outcome indicators (burnout, stress, turnover intention, engagement)
 * are reported separately and never enter the index.
 *
 * Negative-act exposure is a screening indicator from frequency, duration
 * and optional source per act. It never outputs "established bullying",
 * "victim", or "harasser"; one incident is never treated as bullying.
 *
 * Everything above is server-owned; the client only posts raw answers.
 * ════════════════════════════════════════════════════════════════════ */
public sealed class WorkplaceToxicityRunner : IToolRunner
{
    public string ToolCode => "TOXICITY";

    public const string ConfigVersion = "toxicity-v0.2";

    private const string ClaimStage = "research-informed";
    private const int ItemsPerDomain = 5;
    private const int MinItemsPerDomain = 4;
    private const int MaxRawAnswer = 4;

    private sealed record ItemDef(string Id, bool Reverse);

    private sealed record DomainDef(string Key, ItemDef[] Items);

    /* Reverse = true for protective/positive-worded items (higher agreement
     * means lower risk). Direction is applied here only; never trusted from
     * the client. */
    private static readonly DomainDef[] DomainDefs =
    [
        new("D1", [
            new("D1-1", true),   // clear and consistent expectations
            new("D1-2", true),   // constructive handling of work problems
            new("D1-3", false),  // public criticism / belittling
            new("D1-4", true),   // manager support
            new("D1-5", true),   // admits mistakes / responsibility
        ]),
        new("D2", [
            new("D2-1", true),   // can admit mistakes without fear
            new("D2-2", false),  // afraid to raise problems
            new("D2-3", true),   // can disagree without negative consequences
            new("D2-4", true),   // questions and bad news welcomed
            new("D2-5", false),  // speaking up used against someone later
        ]),
        new("D3", [
            new("D3-1", true),   // consistent rules and decisions
            new("D3-2", false),  // favouritism
            new("D3-3", true),   // honest, timely information
            new("D3-4", true),   // decisions explained openly
            new("D3-5", false),  // promises not kept
        ]),
        new("D4", [
            new("D4-1", true),   // manageable workload in normal hours
            new("D4-2", false),  // little control over pace/order
            new("D4-3", true),   // adequate breaks and recovery
            new("D4-4", false),  // work spills into personal time
            new("D4-5", true),   // sufficient staffing
        ]),
        new("D5", [
            new("D5-1", true),   // basic respect and courtesy
            new("D5-2", false),  // humiliating or belittling remarks
            new("D5-3", false),  // gossip / false claims
            new("D5-4", false),  // exclusion / withheld information
            new("D5-5", true),   // harassment/intimidation concerns taken seriously
        ]),
        new("D6", [
            new("D6-1", true),   // learning and development
            new("D6-2", true),   // contributions noticed and appreciated
            new("D6-3", true),   // meaningful work
            new("D6-4", true),   // belonging
            new("D6-5", false),  // no realistic path to grow or advance
        ]),
        new("D7", [
            new("D7-1", true),   // clear responsibilities and priorities
            new("D7-2", false),  // conflicting expectations
            new("D7-3", true),   // major change communicated clearly in advance
            new("D7-4", false),  // persistent job/conditions insecurity
            new("D7-5", true),   // consulted when working conditions change
        ]),
        new("D8", [
            new("D8-1", true),   // can rest after hours without work interruptions
            new("D8-2", false),  // expected to be available outside hours
            new("D8-3", true),   // flexibility for important personal matters
            new("D8-4", false),  // leave / recovery time difficult to take
            new("D8-5", true),   // personal and family life respected
        ]),
    ];

    /* Outcomes are separate from the risk index. "strain" items are direct:
     * higher = more strain. "protective" (engagement) is direct too:
     * higher = more engaged. Direction is carried in the result. */
    private static readonly (string Key, string Direction)[] OutcomeDefs =
    [
        ("burnout", "strain"),
        ("stress", "strain"),
        ("turnoverIntention", "strain"),
        ("engagement", "protective"),
    ];

    private static readonly string[] ExposureActKeys = ["N1", "N2", "N3", "N4", "N5"];
    private static readonly string[] Frequencies = ["never", "once", "few", "monthly", "weekly", "daily"];
    private static readonly string[] Durations = ["lt1m", "m1to5", "ge6m"];
    private static readonly string[] Sources = ["colleague", "manager", "subordinate", "customer", "other", "prefer_not"];

    public ToolRunOutcome Run(JsonElement input)
    {
        var i = ToolInput.Bind<ToxicityInput>(input);

        // ── Risk items (keyed by stable id D1-1 … D8-5) ──
        var rawAnswers = NormalizeDoubleMap(i.Answers);
        var domains = new List<ToxicityDomainResult>(DomainDefs.Length);
        var riskAnswered = 0;
        var answeredValues = new List<double>();

        foreach (var domain in DomainDefs)
        {
            double sum = 0;
            var answered = 0;
            foreach (var item in domain.Items)
            {
                if (!rawAnswers.TryGetValue(item.Id, out var raw) || raw is null) continue;
                var value = ValidateRaw(raw.Value, item.Id, "TOXICITY_ANSWER_RANGE");
                var itemScore = value / (double)MaxRawAnswer * 100.0;
                var risk = item.Reverse ? 100.0 - itemScore : itemScore;
                sum += risk;
                answered++;
                riskAnswered++;
                answeredValues.Add(value);
            }

            var calculable = answered >= MinItemsPerDomain;
            double? score = calculable ? Round1(sum / answered) : null;
            domains.Add(new ToxicityDomainResult(
                domain.Key,
                score,
                score is null ? null : BandFor(score.Value),
                answered,
                ItemsPerDomain,
                calculable));
        }

        var domainArr = domains.ToArray();
        var indexComplete = domainArr.Length == DomainDefs.Length && domainArr.All(d => d.Calculable);
        var overall = indexComplete
            ? Round1(domainArr.Average(d => d.Score!.Value))
            : (double?)null;
        var overallBand = overall is null ? null : BandFor(overall.Value);

        // ── Separate outcome indicators (never added to the index) ──
        var rawOutcomes = NormalizeDoubleMap(i.Outcomes);
        var outcomes = new List<ToxicityOutcomeResult>(OutcomeDefs.Length);
        foreach (var (key, direction) in OutcomeDefs)
        {
            double? score = null;
            var answered = rawOutcomes.TryGetValue(key, out var raw) && raw is not null;
            if (answered)
            {
                var value = ValidateRaw(raw!.Value, key, "TOXICITY_OUTCOME_RANGE");
                score = Round1(value / (double)MaxRawAnswer * 100.0);
            }
            outcomes.Add(new ToxicityOutcomeResult(key, score, answered, direction));
        }

        // ── Response quality: straight-lining check (never changes the score) ──
        var distinctValues = answeredValues.Distinct().Count();
        var straightLining = answeredValues.Count >= 20 && distinctValues == 1;
        var dataQuality = new ToxicityDataQuality(straightLining, answeredValues.Count, distinctValues);

        // ── Negative-act exposure screen (frequency + duration + optional source) ──
        var exposure = ScoreExposure(i.Exposure);

        var result = new ToxicityResult(
            ConfigVersion,
            ClaimStage,
            riskAnswered,
            DomainDefs.Length * ItemsPerDomain,
            MinItemsPerDomain,
            domainArr.Count(d => d.Calculable),
            DomainDefs.Length,
            indexComplete,
            overall,
            overallBand,
            domainArr,
            outcomes.ToArray(),
            exposure,
            dataQuality);

        return new ToolRunOutcome(result, overall, i.Name);
    }

    private static ToxicityExposureResult ScoreExposure(ToxicityExposureInput? input)
    {
        var rawActs = new Dictionary<string, ToxicityExposureActInput?>(StringComparer.OrdinalIgnoreCase);
        if (input?.Acts is not null)
            foreach (var kv in input.Acts)
                rawActs[kv.Key] = kv.Value;

        var answered = false;
        var acts = new List<ToxicityExposureActResult>();
        foreach (var actKey in ExposureActKeys)
        {
            if (!rawActs.TryGetValue(actKey, out var raw) || raw is null) continue;
            var frequency = (raw.Frequency ?? string.Empty).Trim().ToLowerInvariant();
            if (frequency.Length == 0) continue;
            if (!Frequencies.Contains(frequency))
                throw ValuationException.BadRequest(
                    $"مقدار تکرار برای رفتار «{actKey}» نامعتبر است. (TOXICITY_FREQUENCY)");
            answered = true;
            if (frequency == "never") continue;

            string? duration = null;
            if (!string.IsNullOrWhiteSpace(raw.Duration))
            {
                duration = raw.Duration.Trim().ToLowerInvariant();
                if (!Durations.Contains(duration))
                    throw ValuationException.BadRequest(
                        $"مقدار مدت برای رفتار «{actKey}» نامعتبر است. (TOXICITY_DURATION)");
            }

            string? source = null;
            if (!string.IsNullOrWhiteSpace(raw.Source))
            {
                source = raw.Source.Trim().ToLowerInvariant();
                if (!Sources.Contains(source))
                    throw ValuationException.BadRequest(
                        $"مقدار منبع برای رفتار «{actKey}» نامعتبر است. (TOXICITY_SOURCE)");
            }

            var weeklyOrMore = frequency is "weekly" or "daily";
            var prolonged = weeklyOrMore && duration == "ge6m";
            acts.Add(new ToxicityExposureActResult(actKey, frequency, duration, source, weeklyOrMore, prolonged));
        }

        var reported = acts.Count;
        var weeklyCount = acts.Count(a => a.WeeklyOrMore);
        var prolongedCount = acts.Count(a => a.Prolonged);
        string status;
        if (reported == 0) status = "none";
        else if (prolongedCount > 0) status = "prolonged_repeated_exposure";
        else if (weeklyCount > 0) status = "repeated_short_duration";
        else status = "occasional_negative_acts";

        var watch = status is "repeated_short_duration" or "prolonged_repeated_exposure";
        var needsFollowUp = status == "prolonged_repeated_exposure";

        return new ToxicityExposureResult(
            answered,
            reported,
            weeklyCount,
            prolongedCount,
            status,
            watch,
            needsFollowUp,
            acts.ToArray());
    }

    private static Dictionary<string, double?> NormalizeDoubleMap(Dictionary<string, double?>? source)
    {
        var map = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        if (source is null) return map;
        foreach (var kv in source) map[kv.Key] = kv.Value;
        return map;
    }

    private static double ValidateRaw(double value, string id, string code)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > MaxRawAnswer ||
            value != Math.Floor(value))
            throw ValuationException.BadRequest(
                $"پاسخ «{id}» باید عدد صحیح بین ۰ تا ۴ باشد. ({code})");
        return value;
    }

    /// <summary>Provisional v0.1 risk bands (higher = higher risk). Not validated cut-offs.</summary>
    private static string BandFor(double score) =>
        score < 30 ? "low" : score < 50 ? "moderate" : score < 70 ? "elevated" : "high";

    private static double Round1(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    public sealed class ToxicityInput
    {
        public string? Name { get; set; }
        public Dictionary<string, double?>? Answers { get; set; }
        public Dictionary<string, double?>? Outcomes { get; set; }
        public ToxicityExposureInput? Exposure { get; set; }
        public string? Lang { get; set; }
    }

    public sealed class ToxicityExposureInput
    {
        public Dictionary<string, ToxicityExposureActInput?>? Acts { get; set; }
    }

    public sealed class ToxicityExposureActInput
    {
        public string? Frequency { get; set; }
        public string? Duration { get; set; }
        public string? Source { get; set; }
    }

    public sealed record ToxicityDomainResult(
        string Key,
        double? Score,
        string? Band,
        int Answered,
        int Total,
        bool Calculable);

    public sealed record ToxicityOutcomeResult(
        string Key,
        double? Score,
        bool Answered,
        string Direction);

    public sealed record ToxicityExposureActResult(
        string Key,
        string Frequency,
        string? Duration,
        string? Source,
        bool WeeklyOrMore,
        bool Prolonged);

    public sealed record ToxicityExposureResult(
        bool Answered,
        int ReportedActs,
        int WeeklyOrMoreActs,
        int ProlongedActs,
        string Status,
        bool Watch,
        bool NeedsFollowUp,
        ToxicityExposureActResult[] Acts);

    public sealed record ToxicityDataQuality(
        bool StraightLining,
        int AnsweredRiskItems,
        int DistinctRiskValues);

    public sealed record ToxicityResult(
        string ConfigVersion,
        string ClaimStage,
        int RiskItemsAnswered,
        int RiskItemsTotal,
        int MinItemsPerDomain,
        int ComputableDomains,
        int TotalDomains,
        bool IndexComplete,
        double? Overall,
        string? OverallBand,
        ToxicityDomainResult[] Domains,
        ToxicityOutcomeResult[] Outcomes,
        ToxicityExposureResult Exposure,
        ToxicityDataQuality DataQuality);
}
