using ESEvents.Application.Companies;

namespace ESEvents.Application.Chat;

public sealed class ChatAttachmentService(
    IChatAttachmentRepository attachments,
    IChatAttachmentStorage storage,
    ICompanyService companies,
    IGroupMessageService groups,
    IChatRepository directMessages,
    IGroupMessageRepository groupMessages) : IChatAttachmentService
{
    public async Task EnsureTargetAsync(Guid companyId, Guid userId, Guid? receiverId, Guid? groupId, CancellationToken ct = default)
    {
        if (receiverId.HasValue == groupId.HasValue || receiverId == Guid.Empty || groupId == Guid.Empty)
            throw new ArgumentException("Choose one conversation for the attachment.");
        await EnsureMemberAsync(companyId, userId, ct);
        if (groupId.HasValue)
            await groups.GetHistoryAsync(companyId, groupId.Value, userId, 1, ct: ct);
        else
        {
            if (receiverId == userId) throw new ArgumentException("Choose another company member.");
            await EnsureMemberAsync(companyId, receiverId!.Value, ct);
        }
    }

    public async Task<ChatAttachmentObject> DownloadAsync(Guid id, Guid userId, CancellationToken ct = default)
    {
        var attachment = await attachments.GetAsync(id, ct)
            ?? throw new KeyNotFoundException("Attachment not found.");
        if (!attachment.IsUploaded || attachment.MessageTimestamp is null || attachment.ExpiresAtUtc <= DateTime.UtcNow)
            throw new KeyNotFoundException("Attachment is not available.");
        if (attachment.GroupId is null && userId != attachment.UploaderId && userId != attachment.ReceiverId)
            throw new UnauthorizedAccessException("Conversation membership is required.");
        await EnsureTargetAsync(attachment.CompanyId, userId,
            attachment.GroupId is null ? (userId == attachment.UploaderId ? attachment.ReceiverId : attachment.UploaderId) : null,
            attachment.GroupId, ct);
        if (attachment.GroupId.HasValue)
        {
            var message = await groupMessages.GetMessageAsync(attachment.CompanyId, attachment.GroupId.Value,
                attachment.MessageTimestamp.Value, id, ct);
            if (message is null || message.CreatedAtUtc.AddDays(30) <= DateTimeOffset.UtcNow)
                throw new KeyNotFoundException("The attachment message is no longer available.");
        }
        else
        {
            var message = await directMessages.GetMessageAsync(attachment.CompanyId, attachment.UploaderId,
                attachment.ReceiverId!.Value, attachment.MessageTimestamp.Value, id, ct);
            if (message is null || message.IsDeleted || message.CreatedAtUtc.AddDays(30) <= DateTime.UtcNow)
                throw new KeyNotFoundException("The attachment message is no longer available.");
        }
        var stored = await storage.GetAsync(attachment.StorageKey, ct)
            ?? throw new KeyNotFoundException("Attachment storage is unavailable.");
        return stored with { ContentType = attachment.ContentType };
    }

    private async Task EnsureMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        var ids = await companies.GetCompanyIdsForUserAsync(userId, ct);
        if (ids.Count != 1 || ids[0] != companyId || !await companies.IsMemberAsync(companyId, userId, ct))
            throw new UnauthorizedAccessException("Active company membership is required.");
    }
}
