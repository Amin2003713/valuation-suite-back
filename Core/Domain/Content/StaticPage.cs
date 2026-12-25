using Common.Base;

namespace Domain.Content;

/// <summary>
///     Static content page linked from the site footer (about, contact, legal
///     pages). Admin-edited HTML is sanitised with the same allowlist as blog
///     bodies; the public page falls back to its built-in content when a row
///     has no body yet or the API is unreachable.
/// </summary>
public sealed class StaticPage : BaseEntity
{
    /// <summary>Route key, e.g. "about", "contact", "privacy-policy", "terms", "cookie-policy".</summary>
    public string Slug { get; set; } = string.Empty;

    public string TitleFa { get; set; } = string.Empty;
    public string TitleEn { get; set; } = string.Empty;

    /// <summary>Sanitised HTML body.</summary>
    public string BodyFa { get; set; } = string.Empty;
    public string BodyEn { get; set; } = string.Empty;

    public int SortOrder { get; set; }
}
