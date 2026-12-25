using Domain.Common;

namespace Domain.Payments;

/// <summary>
///     Admin-editable payment gateway / pricing settings. Exactly one row is used
///     (the most recently modified one); when it does not exist the appsettings
///     "Zarinpal" section is the source of truth. Letting staff edit the merchant
///     id, sandbox mode and the Pro monthly price from the admin panel avoids
///     redeploys just to change commercial terms.
/// </summary>
public sealed class PaymentSettings : BaseEntity
{
    /// <summary>Zarinpal merchant id (36-char UUID). Empty = gateway not configured.</summary>
    public string MerchantId { get; set; } = string.Empty;

    /// <summary>Sandbox (test) gateway vs production.</summary>
    public bool Sandbox { get; set; } = true;

    /// <summary>Base monthly Pro price in Toman before the multi-month tier discount.</summary>
    public long ProMonthlyPriceToman { get; set; } = 1_000_000;

    /// <summary>Default Pro subscription length in days (used when a payment has no Months).</summary>
    public int ProPlanDurationDays { get; set; } = 30;

    /// <summary>Where the gateway returns the browser after payment.</summary>
    public string FrontendRedirectUrl { get; set; } = string.Empty;

    /// <summary>
    ///     Free-usage period mode: "none" (off), "all-free" (every tool's advanced
    ///     sections are free for everyone) or "new-users-pro" (users registering in
    ///     the window get a Pro account until the end of the window).
    /// </summary>
    public string PromoMode { get; set; } = PromoModes.None;

    /// <summary>Start of the free-usage period (UTC).</summary>
    public DateTime? PromoStartsAt { get; set; }

    /// <summary>End of the free-usage period (UTC).</summary>
    public DateTime? PromoEndsAt { get; set; }
}

/// <summary>Free-usage period modes.</summary>
public static class PromoModes
{
    public const string None = "none";
    public const string AllFree = "all-free";
    public const string NewUsersPro = "new-users-pro";

    public static bool IsKnown(string? mode) =>
        mode is None or AllFree or NewUsersPro;

    public static string Normalize(string? mode) =>
        string.Equals(mode?.Trim(), AllFree, StringComparison.OrdinalIgnoreCase) ? AllFree
        : string.Equals(mode?.Trim(), NewUsersPro, StringComparison.OrdinalIgnoreCase) ? NewUsersPro
        : None;
}
