using ESEvents.Domain.Chat;

namespace ESEvents.Application.Chat;

public sealed record GroupMessageDto(Guid Id, Guid CompanyId, Guid GroupId, Guid SenderId,
    string SenderName, string Content, long Timestamp, DateTimeOffset CreatedAtUtc, Guid? AttachmentId = null);
public sealed record GroupMessageCursor(long Timestamp, Guid MessageId);
public sealed record GroupMessagePage(IReadOnlyList<GroupMessageDto> Messages, GroupMessageCursor? NextCursor);
public sealed record GroupMessageSendResult(Guid MessageId, GroupMessageStatus Status,
    long Timestamp, bool DeliveryPending, string? Error);

public interface IGroupMessageDispatchRepository
{
    Task AddAsync(GroupMessageDispatch message, CancellationToken ct = default);
    Task<GroupMessageDispatch?> GetAsync(Guid companyId, Guid groupId, Guid messageId, CancellationToken ct = default);
    Task<GroupMessageDispatch?> GetForUpdateAsync(Guid companyId, Guid groupId, Guid messageId, CancellationToken ct = default);
    Task<bool> HasEarlierPendingAsync(GroupMessageDispatch message, CancellationToken ct = default);
    Task<IReadOnlyList<GroupMessageDispatch>> GetDueAsync(DateTime nowUtc, int limit, CancellationToken ct = default);
    Task DeleteExpiredReceiptsAsync(DateTime cutoffUtc, CancellationToken ct = default);
}

public interface IGroupMessageDispatcher
{
    Task ProcessAsync(Guid companyId, Guid groupId, Guid messageId, DateTime nowUtc, CancellationToken ct = default);
}

public interface IGroupMessageRepository
{
    Task SaveAsync(GroupMessageDto message, CancellationToken ct = default);
    Task<GroupMessageDto?> GetMessageAsync(Guid companyId, Guid groupId, long timestamp,
        Guid messageId, CancellationToken ct = default);
    Task<IReadOnlyList<GroupMessageDto>> GetHistoryAsync(Guid companyId, Guid groupId, int limit,
        GroupMessageCursor? cursor, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(Guid companyId, Guid groupId, Guid userId, long afterTimestamp,
        CancellationToken ct = default);
}

public interface IGroupMessageNotifier
{
    Task MessageSentAsync(GroupMessageDto message, IReadOnlyList<Guid> recipients, CancellationToken ct = default);
}

public interface IGroupMessageService
{
    Task<GroupMessageSendResult> SendImageAsync(Guid companyId, Guid groupId, Guid senderId,
        Guid attachmentId, CancellationToken ct = default);
    Task<GroupMessageSendResult> SendVoiceAsync(Guid companyId, Guid groupId, Guid senderId,
        Guid attachmentId, CancellationToken ct = default);
    Task<GroupMessageSendResult> SendAsync(Guid companyId, Guid groupId, Guid senderId,
        Guid messageId, string content, CancellationToken ct = default);
    Task<GroupMessageSendResult> GetSendStatusAsync(Guid companyId, Guid groupId, Guid userId,
        Guid messageId, CancellationToken ct = default);
    Task<GroupMessagePage> GetHistoryAsync(Guid companyId, Guid groupId, Guid userId,
        int pageSize = 50, GroupMessageCursor? cursor = null, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(Guid companyId, Guid groupId, Guid userId, CancellationToken ct = default);
    Task MarkAsReadAsync(Guid companyId, Guid groupId, Guid userId, long timestamp, CancellationToken ct = default);
}
