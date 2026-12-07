using ESEvents.Application.Abstractions;
using ESEvents.Domain.Chat;
using Microsoft.Extensions.Logging;

namespace ESEvents.Application.Chat;

public sealed class GroupMessageDispatcher(
    IGroupMessageDispatchRepository dispatches,
    IGroupConversationRepository groups,
    IGroupMessageRepository messages,
    IUnitOfWork work,
    IGroupMessageNotifier notifier,
    ILogger<GroupMessageDispatcher> logger,
    IChatAttachmentRepository attachments) : IGroupMessageDispatcher
{
    public async Task ProcessAsync(Guid companyId, Guid groupId, Guid messageId, DateTime nowUtc, CancellationToken ct = default)
    {
        GroupMessageDto? stored = null;
        Guid[] recipients = [];
        await work.ExecuteInTransactionAsync(async token =>
        {
            var group = await groups.GetForUpdateAsync(companyId, groupId, token);
            var message = await dispatches.GetForUpdateAsync(companyId, groupId, messageId, token);
            if (message is null || message.Status == GroupMessageStatus.Failed || message.DeliveryCompleted) return;
            if (message.CreatedAtUtc.AddDays(30) <= nowUtc)
            {
                if (message.Status == GroupMessageStatus.Pending)
                    message.Fail("Message could not be saved before its retention period expired.");
                else
                    message.MarkDelivered();
                logger.LogWarning("Group message {MessageId} reached its retention deadline.", messageId);
                await work.SaveChangesAsync(token);
                return;
            }
            if (message.NextAttemptAtUtc > nowUtc) return;
            if (message.Status == GroupMessageStatus.Pending)
            {
                if (group is null || group.IsClosed || group.Members.Count == 0)
                {
                    message.Fail("The group closed before this message could be saved.");
                    logger.LogWarning("Canceled queued message {MessageId} because its group closed.", messageId);
                    await work.SaveChangesAsync(token);
                    return;
                }
                // A later successful write must not let read watermarks skip an earlier pending send.
                if (await dispatches.HasEarlierPendingAsync(message, token)) return;
                try
                {
                    await messages.SaveAsync(ToMessage(message), token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    message.Retry(nowUtc);
                    logger.LogWarning(exception, "Persisting queued group message {MessageId} failed; will retry.", messageId);
                    await work.SaveChangesAsync(token);
                    return;
                }
                group.CompleteMessage(message.Timestamp);
                message.MarkSaved(nowUtc);
                await work.SaveChangesAsync(token);
            }
            stored = ToMessage(message);
            recipients = message.Recipients.ToArray();
        }, ct);

        if (stored is null) return;
        if ((await attachments.GetMessageIdsAsync([stored.Id], ct)).Contains(stored.Id))
            stored = stored with { AttachmentId = stored.Id };
        var delivered = false;
        try
        {
            // No outbox/group lock is held while the notifier opens its fresh authorization transaction.
            await notifier.MessageSentAsync(stored, recipients, ct);
            delivered = true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Notifying saved group message {MessageId} failed; will retry.", messageId);
        }
        await work.ExecuteInTransactionAsync(async token =>
        {
            await groups.GetForUpdateAsync(companyId, groupId, token);
            var message = await dispatches.GetForUpdateAsync(companyId, groupId, messageId, token);
            if (message is null || message.Status != GroupMessageStatus.Saved || message.DeliveryCompleted) return;
            if (delivered) message.MarkDelivered();
            else message.Retry(nowUtc);
            await work.SaveChangesAsync(token);
        }, ct);
    }

    private static GroupMessageDto ToMessage(GroupMessageDispatch message) =>
        new(message.Id, message.CompanyId, message.GroupId, message.SenderId,
            message.SenderName, message.Content, message.Timestamp, new DateTimeOffset(message.CreatedAtUtc, TimeSpan.Zero));
}
