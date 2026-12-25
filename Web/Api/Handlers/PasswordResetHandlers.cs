using System.Security.Cryptography;
using System.Text;
using Application.Email;
using Common.Exceptions;
using Domain.Users;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;

namespace Web.Api.Handlers;

public sealed record ForgotPasswordCommand(string? Email) : IRequest<bool>;

public sealed record ResetPasswordCommand(string? Email, string? Code, string? NewPassword) : IRequest<bool>;

/// <summary>Sends a 6-digit password reset code by email (valid 15 minutes).</summary>
public sealed class ForgotPasswordCommandHandler(
    UserManager<ApplicationUser> userManager,
    IEmailSender emailSender,
    IMemoryCache cache,
    IHostEnvironment environment,
    ILogger<ForgotPasswordCommandHandler> logger)
    : IRequestHandler<ForgotPasswordCommand, bool>
{
    public const int CodeMinutes = 15;

    internal sealed class ResetEntry
    {
        public required string CodeHash { get; init; }
        public required DateTime ExpiresAt { get; init; }
        public int Attempts { get; set; }
    }

    internal static string CacheKey(string emailKey) => $"pwd-reset:{emailKey}";

    internal static string Hash(string emailKey, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{emailKey}:{code}")));

    public async Task<bool> Handle(ForgotPasswordCommand request, CancellationToken ct)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (email.Length is < 5 or > 254 || !email.Contains('@'))
            return true; // Do not reveal whether the address exists.

        var user = await userManager.FindByEmailAsync(email);
        if (user is null || !user.IsActive)
            return true;

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        cache.Set(CacheKey(email), new ResetEntry
        {
            CodeHash = Hash(email, code),
            ExpiresAt = DateTime.UtcNow.AddMinutes(CodeMinutes),
        }, TimeSpan.FromMinutes(CodeMinutes + 1));

        if (!emailSender.IsConfigured && environment.IsDevelopment())
            logger.LogWarning("Resend is not configured. Development reset code for {Email}: {Code}", email, code);

        var (subject, html, text) = EmailTemplates.PasswordResetCode(user.DisplayName, code, CodeMinutes);
        await emailSender.SendAsync(new EmailMessage(email, subject, html, text), ct);

        return true;
    }
}

/// <summary>Verifies the reset code and sets the new password.</summary>
public sealed class ResetPasswordCommandHandler(
    UserManager<ApplicationUser> userManager,
    IEmailSender emailSender,
    IMemoryCache cache)
    : IRequestHandler<ResetPasswordCommand, bool>
{
    private const int MaxAttempts = 5;

    public async Task<bool> Handle(ResetPasswordCommand request, CancellationToken ct)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        var code = (request.Code ?? string.Empty).Trim();
        var newPassword = request.NewPassword ?? string.Empty;

        if (newPassword.Length < 6)
            throw new ValuationException("رمز عبور باید حداقل ۶ کاراکتر باشد.");

        if (code.Length != 6 || !code.All(char.IsDigit))
            throw new ValuationException("کد بازیابی باید ۶ رقم باشد.");

        var key = ForgotPasswordCommandHandler.CacheKey(email);
        if (!cache.TryGetValue(key, out ForgotPasswordCommandHandler.ResetEntry? entry) || entry is null ||
            entry.ExpiresAt <= DateTime.UtcNow)
        {
            cache.Remove(key);
            throw new ValuationException("کد بازیابی نامعتبر یا منقضی شده است.");
        }

        var expected = Encoding.UTF8.GetBytes(entry.CodeHash);
        var actual = Encoding.UTF8.GetBytes(ForgotPasswordCommandHandler.Hash(email, code));
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            entry.Attempts++;
            if (entry.Attempts >= MaxAttempts)
                cache.Remove(key);
            throw new ValuationException("کد بازیابی نامعتبر یا منقضی شده است.");
        }

        var user = await userManager.FindByEmailAsync(email);
        if (user is null || !user.IsActive)
        {
            cache.Remove(key);
            throw new ValuationException("حساب کاربری یافت نشد.");
        }

        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var result = await userManager.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
            throw new ValuationException(string.Join(" | ", result.Errors.Select(e => e.Description)));

        cache.Remove(key);

        var (subject, html, text) = EmailTemplates.PasswordChanged(user.DisplayName);
        await emailSender.SendAsync(new EmailMessage(email, subject, html, text), ct);

        return true;
    }
}
