using MediatR;

namespace Application.Admin;

// ════════════════════════════════════════════════════════════════════
// Queries (customer management)
// ════════════════════════════════════════════════════════════════════

/// <summary>KPI dashboard: totals, revenue, tool usage, recent signups.</summary>
public sealed record GetAdminDashboardQuery : IRequest<AdminDashboardResponse>;

/// <summary>Paged customer list with search (name/email) and optional plan/active filter.</summary>
public sealed record GetAdminCustomersQuery(
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    string? Plan = null,
    bool? IsActive = null) : IRequest<AdminCustomerListResponse>;

/// <summary>One customer with payments and tool submissions (results).</summary>
public sealed record GetAdminCustomerQuery(Guid Id) : IRequest<AdminCustomerDetail>;

/// <summary>Paged payments list (optionally by user).</summary>
public sealed record GetAdminPaymentsQuery(
    int Page = 1,
    int PageSize = 20,
    Guid? UserId = null,
    string? Status = null) : IRequest<AdminPaymentListResponse>;

/// <summary>Paged, global submissions explorer (all users) with filters.</summary>
public sealed record GetAdminSubmissionsQuery(
    int Page = 1,
    int PageSize = 20,
    string? ToolCode = null,
    string? Search = null,
    Guid? UserId = null) : IRequest<AdminSubmissionListResponse>;

/// <summary>All packages (pricing manager) — read + delete.</summary>
public sealed record GetAdminPackagesQuery(int Page = 1, int PageSize = 20) : IRequest<AdminPackageListResponse>;

/// <summary>Deletes a package (soft: marks inactive).</summary>
public sealed record DeleteAdminPackageCommand(Guid Id) : IRequest<Guid>;

/// <summary>Full tool catalog with usage stats (for the tools management page).</summary>
public sealed record GetAdminToolsQuery : IRequest<List<AdminToolRow>>;

/// <summary>Paged company list with member and revenue aggregates.</summary>
public sealed record GetAdminCompaniesQuery(
    int Page = 1,
    int PageSize = 20,
    string? Search = null) : IRequest<AdminCompanyListResponse>;

/// <summary>Distinct plan options for the UI (from the domain enum).</summary>
public sealed record GetAdminPlansQuery : IRequest<List<string>>;

// ════════════════════════════════════════════════════════════════════
// Commands (customer management)
// ════════════════════════════════════════════════════════════════════

/// <summary>
///     Modifies a customer: display name, plan (+expiry), active flag.
///     Plan changes go through the domain methods (UpgradeToPro/DowngradeToFree).
/// </summary>
public sealed record UpdateAdminCustomerCommand(
    Guid Id,
    string? DisplayName,
    string? Plan,
    DateTime? PlanExpiresAt,
    bool? IsActive) : IRequest<AdminCustomerRow>;

/// <summary>Sets or removes admin roles on a customer (Admin/Support/Analyst).</summary>
public sealed record SetAdminRolesCommand(Guid Id, List<string> Roles) : IRequest<List<string>>;

/// <summary>Admin-initiated password reset (no old-password check — admin override).</summary>
public sealed record ResetAdminPasswordCommand(Guid Id, string NewPassword) : IRequest;

// ════════════════════════════════════════════════════════════════
// Access & notes management (session 5)
// ════════════════════════════════════════════════════════════

/// <summary>Visual analytics for the admin dashboard (chart-ready, no raw JSON).</summary>
public sealed record GetAdminAnalyticsQuery : IRequest<AdminAnalyticsResponse>;

/// <summary>All active grants (optionally by user) for the access management view.</summary>
public sealed record GetAdminGrantsQuery(Guid? UserId = null) : IRequest<List<AdminGrantRow>>;

/// <summary>Grants/extends a tool access for a user (admin comp or goodwill).</summary>
public sealed record GrantAdminAccessCommand(Guid UserId, string ToolCode, int? Days) : IRequest;

/// <summary>Revokes a grant.</summary>
public sealed record RevokeAdminAccessCommand(Guid GrantId) : IRequest;

/// <summary>Package CRUD (upsert by id; null id creates).</summary>
public sealed record UpsertAdminPackageCommand(
    Guid? Id, string Name, string? Description, int? PickCount,
    List<string> ToolCodes, int? DurationDays, long PriceToman, bool IsActive, int SortOrder) : IRequest<Guid>;

/// <summary>Adviser note on a submission — text and/or voice (base64 audio).</summary>
public sealed record AddSubmissionNoteCommand(
    Guid SubmissionId, string? Text, string? AudioBase64, string? AudioMimeType, int? AudioSeconds)
    : IRequest<AdminNoteRow>;

/// <summary>Customer follow-up question in the advice chat (advice must be paid).</summary>
public sealed record AddCustomerReplyCommand(Guid SubmissionId, string? Text) : IRequest<AdminNoteRow>;

/// <summary>Full advice thread for one submission (adviser view + customer delivery).</summary>
public sealed record GetSubmissionNotesQuery(Guid SubmissionId) : IRequest<List<AdminNoteRow>>;

/// <summary>
///     Submissions with a paid advice purchase — new ones (no messages yet) plus
///     open threads (customer replied after the last staff message). Answered
///     threads stay reachable via the customer/admin submission views.
/// </summary>
public sealed record GetAdviserQueueQuery : IRequest<List<AdminSubmissionRow>>;

/// <summary>
///     Customer fetches (and marks seen) the full advice thread on their own
///     submission, plus whether the advice was purchased and a reply is allowed.
/// </summary>
public sealed record GetMySubmissionNotesQuery(Guid SubmissionId) : IRequest<MyAdviceThreadResponse>;

/// <summary>
///     The customer's most recent advice thread for a tool (their latest submission
///     that has any note or a paid advice payment). Lets the chat survive reloads
///     for auto-computing calculator pages, which create fresh submissions.
/// </summary>
public sealed record GetMyToolAdviceThreadQuery(string ToolCode) : IRequest<MyAdviceThreadResponse?>;

// ════════════════════════════════════════════════════════════════
// Tool content management (editable questions/labels) + company members
// ════════════════════════════════════════════════════════════════

/// <summary>Editable question list of one tool (falls back to seed content).</summary>
public sealed record GetAdminToolQuestionsQuery(string ToolCode) : IRequest<List<AdminQuestionRow>>;

/// <summary>Tool info + questions of one tool for the bilingual content editor.</summary>
public sealed record GetAdminToolContentQuery(string ToolCode) : IRequest<AdminToolContentRow>;

/// <summary>
///     Edits one question: fa lives on the question row, en in the localization row.
///     Empty en values clear the override so the fa text is shown again.
/// </summary>
public sealed record UpdateAdminToolQuestionCommand(
    string ToolCode, string QuestionId,
    string? Text, string? TextEn,
    string? SectionTitle, string? SectionTitleEn,
    string? Placeholder, string? PlaceholderEn,
    string? HelpText, string? HelpTextEn,
    List<QuestionOptionRow>? Options, List<QuestionOptionRow>? OptionsEn) : IRequest<AdminQuestionRow>;

/// <summary>
///     Updates tool-level fields in both languages (fa base + en localization)
///     plus visibility controls: category (valuation | assessment) and active flag.
/// </summary>
public sealed record UpdateAdminToolCommand(
    string ToolCode, string? Title, string? TitleEn,
    string? Description, string? DescriptionEn,
    string? Category = null, bool? IsActive = null) : IRequest<AdminToolRow>;

/// <summary>Admin pricing builder: set advanced/advice prices (Toman) for one tool.</summary>
public sealed record UpdateAdminToolPricesCommand(string ToolCode, long AdvancedPriceToman, long AdvicePriceToman) : IRequest<AdminToolPriceRow>;

/// <summary>Members of one company (admin "see members" modal).</summary>
public sealed record GetAdminCompanyMembersQuery(Guid CompanyId) : IRequest<List<AdminCompanyMemberRow>>;

// ════════════════════════════════════════════════════════════════
// Counter badges (new/unread items per admin section)
// ══════════════════════════════════════════════════════════════

/// <summary>Unread/new counters for the admin sidebar + news area (per admin "seen" state).</summary>
public sealed record GetAdminCountersQuery : IRequest<AdminCountersResponse>;

/// <summary>Acknowledges a section (clears its badge): stores the seen timestamp.</summary>
public sealed record MarkAdminSectionSeenCommand(string SectionKey) : IRequest<Guid>;

public sealed record AdminCountersResponse(
    int NewSubmissions,
    int NewCustomers,
    int NewMessages,
    int AdviserQueueUnseen);

// ════════════════════════════════════════════════════════════════
// Tool reporting (A1): per-tool aggregates with filters
// ══════════════════════════════════════════════════════════════

/// <summary>
///     Server-side aggregates for one tool: overall score min/avg/max,
///     per-dimension min/avg/max, submissions count, daily trend and the
///     overall-score histogram. Filters: date range, industry, company.
/// </summary>
public sealed record GetAdminToolStatsQuery(
    string ToolCode,
    DateTime? From = null,
    DateTime? To = null,
    string? Industry = null,
    Guid? CompanyId = null) : IRequest<AdminToolStatsResponse>;

public sealed record AdminToolStatsStat(double Min, double Avg, double Max, int Count);

public sealed record AdminToolStatsResponse(
    string ToolCode,
    int Count,
    AdminToolStatsStat? Overall,
    List<AdminToolDimensionRow> Dimensions,
    List<AdminToolPoint> Trend,
    List<AdminToolPoint> Histogram);

public sealed record AdminToolDimensionRow(string Key, double Min, double Avg, double Max, int Count);

public sealed record AdminToolPoint(string Label, double Value);

// ════════════════════════════════════════════════════════════════
// User management (admin staff administration)
// ════════════════════════════════════════════════════════════════

/// <summary>Paged user list with role filter and search (name/email) — user manager page.</summary>
public sealed record GetAdminUsersQuery(
    int Page = 1,
    int PageSize = 20,
    string? Search = null,
    string? Role = null) : IRequest<AdminUserListResponse>;

/// <summary>Creates a staff user (admin/support/analyst/adviser) with an initial password.</summary>
public sealed record CreateAdminUserCommand(
    string Name, string Email, string Password, List<string> Roles) : IRequest<AdminUserRow>;

/// <summary>Sets granular permission overrides — reserved for fine-grained access.</summary>
public sealed record SetAdminUserActiveCommand(Guid Id, bool IsActive) : IRequest;

// ════════════════════════════════════════════════════════════════
// Extended reporting + payment gateway settings
// ════════════════════════════════════════════════════════════════

/// <summary>Revenue split, conversion funnel, tool performance and account signals.</summary>
public sealed record GetAdminReportsQuery : IRequest<AdminReportsResponse>;

/// <summary>Effective payment gateway / Pro pricing settings (DB override or appsettings).</summary>
public sealed record GetAdminPaymentSettingsQuery : IRequest<AdminPaymentSettingsResponse>;

/// <summary>Persists gateway / Pro pricing settings; applies to the next checkout immediately.</summary>
public sealed record UpdateAdminPaymentSettingsCommand(
    string MerchantId,
    bool Sandbox,
    long ProMonthlyPriceToman,
    int ProPlanDurationDays,
    string FrontendRedirectUrl) : IRequest<AdminPaymentSettingsResponse>;

// ════════════════════════════════════════════════════════════════════
// Free-usage period (promo): all tools free OR new users get Pro
// ════════════════════════════════════════════════════════════════════

/// <summary>Current free-usage period settings and whether it is active now.</summary>
public sealed record GetAdminPromoSettingsQuery : IRequest<AdminPromoSettingsResponse>;

/// <summary>
///     Saves the free-usage period. Mode: none | all-free | new-users-pro.
///     Times are UTC; both are required when a mode is active.
/// </summary>
public sealed record UpdateAdminPromoSettingsCommand(
    string Mode, DateTime? StartsAt, DateTime? EndsAt) : IRequest<AdminPromoSettingsResponse>;

public sealed record AdminPromoSettingsResponse(
    string Mode,
    DateTime? StartsAt,
    DateTime? EndsAt,
    bool Active,
    DateTime ServerNowUtc);
