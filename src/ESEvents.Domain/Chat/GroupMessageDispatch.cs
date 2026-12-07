using ESEvents.Domain.Common;

namespace ESEvents.Domain.Chat;

public enum GroupMessageStatus { Pending, Saved, Failed }

public sealed class GroupMessageDispatch : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid GroupId { get; private set; }
    public Guid SenderId { get; private set; }
    public string SenderName { get; private set; } = string.Empty;
    public string Content { get; private set; } = string.Empty;
    public string ContentHash { get; private set; } = string.Empty;
    public long Timestamp { get; private set; }
    public Guid[] Recipients { get; private set; } = [];
    public GroupMessageStatus Status { get; private set; }
    public bool DeliveryCompleted { get; private set; }
    public int Attempts { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public string? LastError { get; private set; }

    private GroupMessageDispatch() { }

    public static GroupMessageDispatch Create(Guid messageId, Guid companyId, Guid groupId, Guid senderId,
        string senderName, string content, string contentHash, long timestamp, Guid[] recipients)
    {
        if (messageId == Guid.Empty || companyId == Guid.Empty || groupId == Guid.Empty || senderId == Guid.Empty ||
            string.IsNullOrWhiteSpace(content) || content.Length > 5000 || timestamp <= 0)
            throw new ArgumentException("A valid group message is required.");
        var message = new GroupMessageDispatch
        {
            Id = messageId, CompanyId = companyId, GroupId = groupId, SenderId = senderId,
            SenderName = senderName, Content = content, ContentHash = contentHash,
            Timestamp = timestamp, Recipients = recipients.ToArray()
        };
        message.NextAttemptAtUtc = message.CreatedAtUtc;
        return message;
    }

    public void MarkSaved(DateTime nowUtc)
    {
        if (Status != GroupMessageStatus.Pending)
            throw new InvalidOperationException("Only a pending message can be marked saved.");
        Status = GroupMessageStatus.Saved;
        Attempts = 0;
        LastError = null;
        NextAttemptAtUtc = nowUtc;
        Touch();
    }

    public void MarkDelivered()
    {
        if (Status != GroupMessageStatus.Saved)
            throw new InvalidOperationException("Only a saved message can complete notification.");
        DeliveryCompleted = true;
        LastError = null;
        Content = string.Empty;
        SenderName = string.Empty;
        Recipients = [];
        Touch();
    }

    public void Retry(DateTime nowUtc)
    {
        if (Status == GroupMessageStatus.Failed || DeliveryCompleted)
            throw new InvalidOperationException("Completed messages cannot be retried.");
        Attempts++;
        LastError = Status == GroupMessageStatus.Pending
            ? "Message is pending; storage will be retried."
            : "Message is saved; live notification will be retried.";
        NextAttemptAtUtc = nowUtc.AddSeconds(Math.Min(300, Math.Pow(2, Math.Min(Attempts, 9))));
        Touch();
    }

    public void Fail(string reason)
    {
        if (Status != GroupMessageStatus.Pending)
            throw new InvalidOperationException("Only a pending message can be canceled.");
        Status = GroupMessageStatus.Failed;
        LastError = reason;
        Content = string.Empty;
        SenderName = string.Empty;
        Recipients = [];
        Touch();
    }
}
