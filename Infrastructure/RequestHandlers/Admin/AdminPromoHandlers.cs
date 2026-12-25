using Application.Admin;
using Application.Interfaces.Base;
using Application.Payments;
using Common.Exceptions;
using Domain.Payments;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace RequestHandler.Admin;

/// <summary>Reads the free-usage period stored on the payment settings row.</summary>
public sealed class GetAdminPromoSettingsQueryHandler(IPaymentSettingsProvider provider)
    : IRequestHandler<GetAdminPromoSettingsQuery, AdminPromoSettingsResponse>
{
    public async Task<AdminPromoSettingsResponse> Handle(GetAdminPromoSettingsQuery request, CancellationToken ct)
    {
        var s = await provider.GetAsync(ct);
        var now = DateTime.UtcNow;
        return new AdminPromoSettingsResponse(
            PromoModes.Normalize(s.PromoMode), s.PromoStartsAt, s.PromoEndsAt,
            s.IsPromoActive(now), now);
    }
}

/// <summary>Saves the free-usage period and drops the cached settings snapshot.</summary>
public sealed class UpdateAdminPromoSettingsCommandHandler(
    ICommandRepository<PaymentSettings> commands,
    IQueryRepository<PaymentSettings> queries,
    IPaymentSettingsProvider provider,
    IMemoryCache cache)
    : IRequestHandler<UpdateAdminPromoSettingsCommand, AdminPromoSettingsResponse>
{
    public async Task<AdminPromoSettingsResponse> Handle(UpdateAdminPromoSettingsCommand request, CancellationToken ct)
    {
        var mode = request.Mode?.Trim().ToLowerInvariant() ?? PromoModes.None;
        if (!PromoModes.IsKnown(mode))
            throw ValuationException.BadRequest("حالت دورهٔ رایگان معتبر نیست.");

        DateTime? startsAt = null, endsAt = null;
        if (mode != PromoModes.None)
        {
            if (request.StartsAt is null || request.EndsAt is null)
                throw ValuationException.BadRequest("برای دورهٔ رایگان، زمان شروع و پایان را وارد کنید.");

            startsAt = ToUtc(request.StartsAt.Value);
            endsAt = ToUtc(request.EndsAt.Value);

            if (endsAt <= startsAt)
                throw ValuationException.BadRequest("زمان پایان باید بعد از زمان شروع باشد.");
        }

        var row = await queries.FirstOrDefaultAsync(predicate: null, cancellationToken: ct);
        if (row is null)
        {
            /* Keep the effective payment settings when creating the row for the first
             * time, so saving a promo period does not reset the gateway config. */
            var current = await provider.GetAsync(ct);
            row = new PaymentSettings
            {
                MerchantId = current.MerchantId,
                Sandbox = current.Sandbox,
                ProMonthlyPriceToman = current.ProMonthlyPriceToman,
                ProPlanDurationDays = current.ProPlanDurationDays,
                FrontendRedirectUrl = current.FrontendRedirectUrl,
            };
            commands.Add(row, saveNow: false);
        }

        row.PromoMode = mode;
        row.PromoStartsAt = startsAt;
        row.PromoEndsAt = endsAt;
        row.ModifiedAt = DateTime.UtcNow;

        await commands.SaveChangesAsync(ct);
        cache.Remove(PaymentSettingsCache.Key);

        var now = DateTime.UtcNow;
        var active = mode != PromoModes.None && startsAt <= now && now < endsAt;
        return new AdminPromoSettingsResponse(mode, startsAt, endsAt, active, now);
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
