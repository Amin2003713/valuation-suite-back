using Common.Base;

namespace Domain.Tools;

public enum ToolKind
{
    /// <summary>Question/answer based assessment scored by the backend.</summary>
    Assessment = 1,
    /// <summary>Typed-input calculator (valuation engine).</summary>
    Calculator = 2,
}

/// <summary>
///     A tool registered by the backend. The client is pure UI: it renders the form
///     described by <see cref="SchemaJson"/> (defaults, labels, reference data) and sends
///     user input to the tool's run endpoint. All math lives in the backend.
/// </summary>
public sealed class ToolForm : BaseEntity
{
    public string ToolCode { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public ToolKind Kind { get; set; }
    /// <summary>JSON document with defaults, field metadata and static reference tables.</summary>
    public string SchemaJson { get; set; } = "{}";

    public int SortOrder { get; set; }

    /// <summary>Toman price to unlock the tool's *advanced* result sections. 0 = free advanced.</summary>
    public long AdvancedPriceToman { get; set; }

    /// <summary>Frontend route of the tool ("idea-assessment", "brand-valuation", ...).</summary>
    public string Route { get; set; } = string.Empty;

    /// <summary>Toman price for one paid adviser review of a submission of this tool. 0 = advice not offered.</summary>
    public long AdvicePriceToman { get; set; }

    /// <summary>
    ///     Tool family shown in the app navigation ("valuation" or "assessment").
    ///     Admins edit it in /admin/tools. The valuation family is staff-only:
    ///     it is hidden from the public catalog and non-staff users.
    /// </summary>
    public string Category { get; set; } = ToolCategories.Assessment;

    /// <summary>
    ///     Whether the tool is offered to users. Separate from BaseEntity.IsActive
    ///     (soft delete) because inactive entities are filtered out globally.
    /// </summary>
    public bool IsPublished { get; set; } = true;

    public static ToolForm Create(
        string code, string title, string? description, ToolKind kind, string schemaJson,
        int sortOrder, long advancedPriceToman = 0, string route = "", long advicePriceToman = 0,
        string category = ToolCategories.Assessment) =>
        new()
        {
            ToolCode = code, Title = title, Description = description, Kind = kind,
            SchemaJson = schemaJson, SortOrder = sortOrder,
            AdvancedPriceToman = advancedPriceToman, Route = route, AdvicePriceToman = advicePriceToman,
            Category = string.IsNullOrWhiteSpace(category) ? ToolCategories.Assessment : category,
        };

    /// <summary>Returns true when a category is hidden from non-staff users.</summary>
    public bool IsHiddenForUsers() => ToolCategories.IsUserHidden(Category);
}

/// <summary>Tool categories shown in nav menus and editable by admins.</summary>
public static class ToolCategories
{
    public const string Valuation = "valuation";
    public const string Assessment = "assessment";

    public static readonly string[] All = [Valuation, Assessment];

    /// <summary>The valuation family is visible to staff only.</summary>
    public static bool IsUserHidden(string? category) =>
        string.Equals(category, Valuation, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? category) =>
        string.Equals(category?.Trim(), Valuation, StringComparison.OrdinalIgnoreCase)
            ? Valuation
            : Assessment;

    public static bool IsKnown(string? category) =>
        All.Any(c => string.Equals(c, category?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
///     A persisted run/submission of a tool: the raw input, the backend-computed
///     result and a normalized 0-100 overall score (where the tool has one).
/// </summary>
public sealed class ToolSubmission : BaseEntity
{
    public Guid UserId { get; set; }
    public string ToolCode { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string InputJson { get; set; } = "{}";
    public string ResultJson { get; set; } = "{}";
    /// <summary>Normalized 0-100 score when the tool produces one; null for pure calculators.</summary>
    public double? OverallScore { get; set; }

    /// <summary>
    ///     Snapshot of the submitting user's company at run time. The benchmark
    ///     (spider-web) charts group submissions by industry, and capturing the
    ///     values per run keeps history stable when a user later edits their
    ///     profile. Null for legacy submissions (excluded from area groupings
    ///     but still counted in overall stats).
    /// </summary>
    public Guid? CompanyId { get; set; }
    public string? CompanyName { get; set; }
    public string? Industry { get; set; }

    public static ToolSubmission Create(Guid userId, string toolCode, string? name, string inputJson, string resultJson, double? overallScore) =>
        new() { UserId = userId, ToolCode = toolCode, Name = name, InputJson = inputJson, ResultJson = resultJson, OverallScore = overallScore };
}
