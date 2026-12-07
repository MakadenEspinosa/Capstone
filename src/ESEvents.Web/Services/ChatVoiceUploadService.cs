using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;

namespace ESEvents.Web.Services;

public sealed class ChatVoiceUploadService(IChatAttachmentService access, IChatAttachmentRepository attachments,
    IChatAttachmentStorage storage, IUnitOfWork work, ChatVoiceProcessor processor)
{
    public async Task<Guid> UploadAsync(Guid id, Guid companyId, Guid userId, Guid? receiverId, Guid? groupId,
        Stream recording, string contentType, CancellationToken ct = default)
    {
        await access.EnsureTargetAsync(companyId, userId, receiverId, groupId, ct);
        var bytes = await processor.ProcessAsync(recording, contentType, ct);
        await ChatAttachmentWriter.WriteAsync(attachments, storage, work, id, companyId, userId,
            receiverId, groupId, "audio/mpeg", bytes, ct);
        return id;
    }
}
