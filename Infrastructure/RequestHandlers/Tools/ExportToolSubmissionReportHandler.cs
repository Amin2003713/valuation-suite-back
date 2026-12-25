using Application.Interfaces;
using Application.Tools;
using Common.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace RequestHandlers.Tools;

/// <summary>
///     Server-generated PDF report for one stored run. Every owner can download the
///     simple version (cover, TOC, questions + answers, simple analytics); Pro
///     subscribers and buyers of the tool's advanced section get the full version
///     with advanced analytics. Staff (admin/adviser/support/analyst) can download
///     any submission's full report for support and advice work. The PDF is stored
///     on disk per submission so staff and advisers get the same generated file.
/// </summary>
public sealed record ExportToolSubmissionReportQuery(Guid SubmissionId) : IRequest<ToolSubmissionReport>;

public sealed record ToolSubmissionReport(string FileName, byte[] Pdf);

public sealed class ExportToolSubmissionReportQueryHandler(
    IToolSubmissionQueries submissions,
    ICurrentUserAccessor currentUser,
    IEntitlementService entitlements,
    SubmissionPdfService pdf) : IRequestHandler<ExportToolSubmissionReportQuery, ToolSubmissionReport>
{
    public async Task<ToolSubmissionReport> Handle(
        ExportToolSubmissionReportQuery request, CancellationToken ct)
    {
        if (currentUser.UserId == Guid.Empty)
            throw ValuationException.Forbidden("برای دریافت گزارش ابتدا وارد حساب خود شوید.");

        var row = await submissions.All
            .FirstOrDefaultAsync(s => s.Id == request.SubmissionId, ct)
            ?? throw ValuationException.NotFound("نتیجه یافت نشد.");

        if (row.UserId != currentUser.UserId && !currentUser.IsStaff)
            throw ValuationException.Forbidden("این ارزیابی متعلق به شما نیست.");

        bool includeAdvanced;
        if (currentUser.IsStaff)
        {
            // Admins / advisers get the full report for any submission.
            includeAdvanced = true;
        }
        else
        {
            var isPro = await entitlements.IsProAsync(currentUser.UserId, ct);
            includeAdvanced = await entitlements.CanViewAdvancedAsync(currentUser.UserId, row.ToolCode, isPro, ct);
        }

        var bytes = await pdf.GetOrCreateAsync(row, includeAdvanced, ct);
        return new ToolSubmissionReport($"{row.ToolCode}-{row.Id:N}.pdf", bytes);
    }
}
