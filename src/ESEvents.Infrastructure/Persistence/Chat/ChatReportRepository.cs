using ESEvents.Application.Chat;
using ESEvents.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace ESEvents.Infrastructure.Persistence.Chat;

internal sealed class ChatReportRepository(AppDbContext db) : IChatReportRepository
{
    public async Task AddAsync(ChatReport report, CancellationToken ct = default)
    {
        await db.ChatReports.AddAsync(report, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ChatReport>> GetForReviewerAsync(
        Guid companyId, Guid reviewerId, CancellationToken ct = default) =>
        await db.ChatReports.AsNoTracking()
            .Where(report => report.CompanyId == companyId && report.ReportedUserId != reviewerId)
            .OrderByDescending(report => report.CreatedAtUtc).ToArrayAsync(ct);

    public async Task<bool> DeleteForReviewerAsync(
        Guid companyId, Guid reviewerId, Guid reportId, CancellationToken ct = default)
    {
        var report = await db.ChatReports.FirstOrDefaultAsync(item =>
            item.Id == reportId && item.CompanyId == companyId && item.ReportedUserId != reviewerId, ct);
        if (report is null) return false;
        db.ChatReports.Remove(report);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
