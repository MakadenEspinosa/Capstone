namespace ESEvents.Application.Chat;

public sealed record ReportMessageSelection(Guid MessageId, long Timestamp);
public sealed record ChatReportExcerpt(Guid MessageId, Guid SenderId, DateTime CreatedAtUtc, string Content, string? SenderName = null);
public sealed record ChatReportDto(Guid Id, Guid ReporterId, Guid ReportedUserId, string ReporterName, string ReportedUserName, string Description,
    DateTime CreatedAtUtc, IReadOnlyList<ChatReportExcerpt> Excerpts, string? GroupName = null);

public interface IChatReportService
{
    Task SubmitAsync(Guid companyId, Guid reporterId, Guid reportedUserId, string description,
        IReadOnlyList<ReportMessageSelection> selections, CancellationToken ct = default);
    Task SubmitGroupAsync(Guid companyId, Guid groupId, Guid reporterId, Guid reportedUserId, string description,
        IReadOnlyList<ReportMessageSelection> selections, CancellationToken ct = default);
    Task<IReadOnlyList<ChatReportDto>> GetForReviewerAsync(Guid companyId, Guid reviewerId, CancellationToken ct = default);
    Task ResolveAsync(Guid companyId, Guid reviewerId, Guid reportId, CancellationToken ct = default);
}
