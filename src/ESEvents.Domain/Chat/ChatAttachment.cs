namespace ESEvents.Domain.Chat;

public sealed class ChatAttachment
{
    public Guid Id { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid UploaderId { get; private set; }
    public Guid? ReceiverId { get; private set; }
    public Guid? GroupId { get; private set; }
    public string StorageKey { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public long SizeBytes { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public bool IsUploaded { get; private set; }
    public long? MessageTimestamp { get; private set; }

    private ChatAttachment() { }

    public static ChatAttachment Create(Guid id, Guid companyId, Guid uploaderId,
        Guid? receiverId, Guid? groupId, string contentType, long sizeBytes)
    {
        if (id == Guid.Empty || companyId == Guid.Empty || uploaderId == Guid.Empty ||
            (receiverId.HasValue == groupId.HasValue) || receiverId == Guid.Empty ||
            groupId == Guid.Empty || receiverId == uploaderId)
            throw new ArgumentException("An attachment requires one valid conversation target.");
        if (contentType is not ("image/jpeg" or "image/png" or "image/webp" or "audio/mpeg") ||
            sizeBytes <= 0 || sizeBytes > (contentType == "audio/mpeg" ? 2 * 1024 * 1024 : 5 * 1024 * 1024))
            throw new ArgumentException("Unsupported attachment type or size.");
        var now = DateTime.UtcNow;
        return new ChatAttachment
        {
            Id = id, CompanyId = companyId, UploaderId = uploaderId,
            ReceiverId = receiverId, GroupId = groupId,
            StorageKey = $"chat-attachments/{companyId:N}/{id:N}",
            ContentType = contentType, SizeBytes = sizeBytes, CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(1)
        };
    }

    public void CompleteUpload() => IsUploaded = true;

    public void Bind(Guid companyId, Guid senderId, Guid? receiverId, Guid? groupId, long timestamp)
    {
        if (CompanyId != companyId || UploaderId != senderId || ReceiverId != receiverId || GroupId != groupId)
            throw new UnauthorizedAccessException("This attachment belongs to a different conversation or sender.");
        if (!IsUploaded || ExpiresAtUtc <= DateTime.UtcNow)
            throw new ArgumentException("The attachment upload is incomplete or expired.");
        if (MessageTimestamp.HasValue && MessageTimestamp != timestamp)
            throw new ArgumentException("An attachment can be used in only one message.");
        MessageTimestamp = timestamp;
        ExpiresAtUtc = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).UtcDateTime.AddDays(30);
    }
}
