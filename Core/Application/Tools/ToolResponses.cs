namespace Application.Tools;

public record ToolFormSummary(
    string ToolCode,
    string Title,
    string? Description,
    string Kind,
    int SortOrder,
    string Route,
    long AdvancedPriceToman,
    long AdvicePriceToman,
    string Lang,
    string Category = "assessment",
    bool IsActive = true);

public record ToolFormResponse(
    string ToolCode,
    string Title,
    string? Description,
    string Kind,
    JsonElement Schema,
    string Route,
    long AdvancedPriceToman,
    long AdvicePriceToman,
    string Lang,
    /// <summary>Standard, methods and element coverage the tool is aligned to.</summary>
    ToolStandardRow? Standard = null);

public record ToolRunResponse(
    Guid SubmissionId,
    string ToolCode,
    JsonElement Result,
    double? OverallScore,
    bool AdvancedIncluded);

public record ToolSubmissionResponse(
    Guid Id,
    string ToolCode,
    string? Name,
    JsonElement Input,
    JsonElement Result,
    double? OverallScore,
    DateTime CreatedAt,
    string Language,
    string Status);
