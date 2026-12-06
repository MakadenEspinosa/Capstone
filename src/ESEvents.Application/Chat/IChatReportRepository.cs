using ESEvents.Domain.Chat;

namespace ESEvents.Application.Chat;

public interface IChatReportRepository
{
    Task AddAsync(ChatReport report, CancellationToken ct = default);
    Task<IReadOnlyList<ChatReport>> GetForReviewerAsync(Guid companyId, Guid reviewerId, CancellationToken ct = default);
    Task<bool> DeleteForReviewerAsync(Guid companyId, Guid reviewerId, Guid reportId, CancellationToken ct = default);
}
