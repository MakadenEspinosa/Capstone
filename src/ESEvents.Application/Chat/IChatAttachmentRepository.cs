using ESEvents.Domain.Chat;

namespace ESEvents.Application.Chat;

public interface IChatAttachmentRepository
{
    Task<ChatAttachment?> GetAsync(Guid id, CancellationToken ct = default);
    Task<ChatAttachment?> GetForUpdateAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlySet<Guid>> GetMessageIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
    Task AddAsync(ChatAttachment attachment, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetExpiredIdsAsync(DateTime nowUtc, int limit, CancellationToken ct = default);
    void Remove(ChatAttachment attachment);
}

public sealed record ChatAttachmentObject(Stream Content, string ContentType);

public interface IChatAttachmentStorage
{
    Task PutAsync(string key, Stream content, string contentType, CancellationToken ct = default);
    Task<ChatAttachmentObject?> GetAsync(string key, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
}

public interface IChatAttachmentService
{
    Task EnsureTargetAsync(Guid companyId, Guid userId, Guid? receiverId, Guid? groupId, CancellationToken ct = default);
    Task<ChatAttachmentObject> DownloadAsync(Guid id, Guid userId, CancellationToken ct = default);
}
