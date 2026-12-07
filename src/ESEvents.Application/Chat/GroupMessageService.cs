using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace ESEvents.Application.Chat;

public sealed class GroupMessageService(
    IGroupConversationRepository groups,
    IGroupMessageRepository messages,
    ICompanyRepository companies,
    IUnitOfWork unitOfWork,
    IGroupMessageDispatchRepository dispatches,
    ILogger<GroupMessageService> logger,
    IChatAttachmentRepository attachments) : IGroupMessageService
{
    public async Task<GroupMessageSendResult> SendAsync(
        Guid companyId, Guid groupId, Guid senderId, Guid messageId, string content, CancellationToken ct = default)
        => await SendCoreAsync(companyId, groupId, senderId, messageId, content, null, ct);

    public Task<GroupMessageSendResult> SendImageAsync(Guid companyId, Guid groupId, Guid senderId,
        Guid attachmentId, CancellationToken ct = default) =>
        SendCoreAsync(companyId, groupId, senderId, attachmentId, "Shared image", "image/webp", ct);

    public Task<GroupMessageSendResult> SendVoiceAsync(Guid companyId, Guid groupId, Guid senderId,
        Guid attachmentId, CancellationToken ct = default) =>
        SendCoreAsync(companyId, groupId, senderId, attachmentId, "Voice message", "audio/mpeg", ct);

    private async Task<GroupMessageSendResult> SendCoreAsync(Guid companyId, Guid groupId, Guid senderId,
        Guid messageId, string content, string? attachmentType, CancellationToken ct)
    {
        if (messageId == Guid.Empty) throw new ArgumentException("A stable message ID is required.", nameof(messageId));
        if (string.IsNullOrWhiteSpace(content) || content.Length > 5000)
            throw new ArgumentException("Message must contain 1 to 5000 characters.", nameof(content));
        var normalized = content.Trim();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        GroupMessageDispatch? message = null;
        await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var group = await GetLockedGroupAsync(companyId, groupId, senderId, token);
            var attachment = await attachments.GetForUpdateAsync(messageId, token);
            if (attachmentType is not null && attachment is null) throw new KeyNotFoundException("Attachment upload was not found.");
            if (attachment is not null && attachment.ContentType != attachmentType)
                throw new ArgumentException("The attachment type does not match the requested message.");
            message = await dispatches.GetAsync(companyId, groupId, messageId, token);
            if (message is not null)
            {
                if (message.SenderId != senderId || message.ContentHash != hash)
                    throw new ArgumentException("This message ID has already been used for a different send.", nameof(messageId));
                attachment?.Bind(companyId, senderId, null, groupId, message.Timestamp);
                return;
            }
            var active = await companies.GetActiveMembersAsync(companyId, Guid.Empty, token);
            var recipients = group.Members.Select(member => member.UserId)
                .Where(id => active.Any(user => user.UserId == id)).ToArray();
            var locked = await companies.LockMembersForShareAsync(companyId, recipients, token);
            if (locked.Count != recipients.Length)
                throw new UnauthorizedAccessException("Group membership changed. Reload and try again.");
            var sender = active.Single(user => user.UserId == senderId);
            var timestamp = group.ReserveMessageTimestamp(senderId);
            attachment?.Bind(companyId, senderId, null, groupId, timestamp);
            message = GroupMessageDispatch.Create(messageId, companyId, groupId, senderId,
                $"{sender.FirstName} {sender.LastName}".Trim(), normalized, hash, timestamp, recipients);
            await dispatches.AddAsync(message, token);
            await unitOfWork.SaveChangesAsync(token);
        }, ct);
        logger.LogInformation("Group message {MessageId} accepted for company {CompanyId}", message!.Id, companyId);
        return ToResult(message);
    }

    public async Task<GroupMessageSendResult> GetSendStatusAsync(
        Guid companyId, Guid groupId, Guid userId, Guid messageId, CancellationToken ct = default)
    {
        GroupMessageDispatch? message = null;
        await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await GetLockedGroupAsync(companyId, groupId, userId, token);
            message = await dispatches.GetAsync(companyId, groupId, messageId, token)
                ?? throw new KeyNotFoundException("Message send was not found.");
            if (message.SenderId != userId)
                throw new UnauthorizedAccessException("Only the sender can view this send status.");
        }, ct);
        return ToResult(message!);
    }

    private static GroupMessageSendResult ToResult(GroupMessageDispatch message) =>
        new(message.Id, message.Status, message.Timestamp,
            message.Status == GroupMessageStatus.Saved && !message.DeliveryCompleted, message.LastError);

    public async Task<GroupMessagePage> GetHistoryAsync(Guid companyId, Guid groupId, Guid userId,
        int pageSize = 50, GroupMessageCursor? cursor = null, CancellationToken ct = default)
    {
        if (pageSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (cursor is not null && (cursor.Timestamp < 0 || cursor.MessageId == Guid.Empty))
            throw new ArgumentException("Invalid history cursor.", nameof(cursor));
        GroupMessagePage? page = null;
        await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await GetLockedGroupAsync(companyId, groupId, userId, token);
            var found = await messages.GetHistoryAsync(companyId, groupId, pageSize + 1, cursor, token);
            var imageIds = await attachments.GetMessageIdsAsync(found.Select(item => item.Id).ToArray(), token);
            var selected = found.Take(pageSize).Select(item =>
                imageIds.Contains(item.Id) ? item with { AttachmentId = item.Id } : item).ToArray();
            page = new GroupMessagePage(selected, found.Count > pageSize
                ? new GroupMessageCursor(selected[^1].Timestamp, selected[^1].Id) : null);
        }, ct);
        return page!;
    }

    public async Task<int> GetUnreadCountAsync(Guid companyId, Guid groupId, Guid userId, CancellationToken ct = default)
    {
        var count = 0;
        await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var group = await GetLockedGroupAsync(companyId, groupId, userId, token);
            var member = group.Members.Single(item => item.UserId == userId);
            count = await messages.GetUnreadCountAsync(companyId, groupId, userId, member.LastReadTimestamp, token);
        }, ct);
        return count;
    }

    public Task MarkAsReadAsync(Guid companyId, Guid groupId, Guid userId, long timestamp, CancellationToken ct = default) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            var group = await GetLockedGroupAsync(companyId, groupId, userId, token);
            group.MarkAsRead(userId, timestamp);
            await unitOfWork.SaveChangesAsync(token);
        }, ct);

    private async Task<GroupConversation> GetLockedGroupAsync(Guid companyId, Guid groupId, Guid userId, CancellationToken ct)
    {
        var locked = await companies.LockMembersForShareAsync(companyId, [userId], ct);
        var memberships = await companies.GetForUserAsync(userId, ct);
        if (locked.Count != 1 || memberships.Count != 1 || memberships[0].Id != companyId ||
            !await companies.IsMemberAsync(companyId, userId, ct))
            throw new UnauthorizedAccessException("An active company membership is required.");
        var group = await groups.GetForUpdateAsync(companyId, groupId, ct)
            ?? throw new KeyNotFoundException("Group was not found.");
        if (group.IsClosed || !group.Members.Any(member => member.UserId == userId))
            throw new UnauthorizedAccessException("Active group membership is required.");
        return group;
    }
}
