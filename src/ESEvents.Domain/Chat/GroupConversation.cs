using ESEvents.Domain.Common;

namespace ESEvents.Domain.Chat;

public sealed class GroupConversation : Entity
{
    public const int MaximumParticipants = 5;
    public const int MaximumNameLength = 100;

    private readonly List<GroupConversationMember> _members = [];

    public Guid CompanyId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public bool IsClosed { get; private set; }
    public long LastMessageTimestamp { get; private set; }
    public long LastQueuedTimestamp { get; private set; }
    public IReadOnlyCollection<GroupConversationMember> Members => _members;

    private GroupConversation() { }

    public static GroupConversation Create(Guid companyId, Guid creatorId, string name, IEnumerable<Guid> otherUserIds)
    {
        if (companyId == Guid.Empty || creatorId == Guid.Empty)
            throw new ArgumentException("Company and creator are required.");
        ArgumentNullException.ThrowIfNull(otherUserIds);
        var users = otherUserIds.ToArray();
        if (users.Length < 2 || users.Length >= MaximumParticipants ||
            users.Any(id => id == Guid.Empty || id == creatorId) || users.Distinct().Count() != users.Length)
            throw new ArgumentException("Choose two to four distinct other participants.", nameof(otherUserIds));

        var group = new GroupConversation { CompanyId = companyId };
        group.SetName(name);
        group._members.Add(new GroupConversationMember(group.Id, companyId, creatorId));
        group._members.AddRange(users.Select(id => new GroupConversationMember(group.Id, companyId, id)));
        return group;
    }

    public void Rename(Guid actorId, string name)
    {
        EnsureMember(actorId);
        SetName(name);
        Touch();
    }

    public void AddMember(Guid actorId, Guid userId)
    {
        EnsureMember(actorId);
        if (userId == Guid.Empty || _members.Any(member => member.UserId == userId))
            throw new ArgumentException("Choose a user who is not already in the group.", nameof(userId));
        if (_members.Count >= MaximumParticipants)
            throw new InvalidOperationException("The group has reached its participant limit.");
        _members.Add(new GroupConversationMember(Id, CompanyId, userId));
        Touch();
    }

    public void RemoveMember(Guid actorId, Guid userId)
    {
        EnsureMember(actorId);
        var member = _members.FirstOrDefault(item => item.UserId == userId)
            ?? throw new ArgumentException("User is not a group member.", nameof(userId));
        _members.Remove(member);
        if (_members.Count == 0) IsClosed = true;
        Touch();
    }

    private void EnsureMember(Guid userId)
    {
        if (IsClosed || !_members.Any(member => member.UserId == userId))
            throw new UnauthorizedAccessException("Active group membership is required.");
    }

    public void SetMuted(Guid userId, bool muted)
    {
        EnsureMember(userId);
        _members.Single(member => member.UserId == userId).SetMuted(muted);
    }

    public void SetArchived(Guid userId, bool archived)
    {
        EnsureMember(userId);
        _members.Single(member => member.UserId == userId).SetArchived(archived);
    }

    public long AddMessage(Guid senderId)
    {
        var timestamp = ReserveMessageTimestamp(senderId);
        CompleteMessage(timestamp);
        return timestamp;
    }

    public long ReserveMessageTimestamp(Guid senderId)
    {
        EnsureMember(senderId);
        LastQueuedTimestamp = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Math.Max(LastQueuedTimestamp, LastMessageTimestamp) + 1);
        Touch();
        return LastQueuedTimestamp;
    }

    public void CompleteMessage(long timestamp)
    {
        if (timestamp <= 0 || timestamp > LastQueuedTimestamp)
            throw new ArgumentException("Message timestamp was not reserved.", nameof(timestamp));
        LastMessageTimestamp = Math.Max(LastMessageTimestamp, timestamp);
        foreach (var member in _members) member.SetArchived(false);
        Touch();
    }

    public void MarkAsRead(Guid userId, long timestamp)
    {
        EnsureMember(userId);
        if (timestamp < 0 || timestamp > LastMessageTimestamp)
            throw new ArgumentException("Read timestamp is outside the group history.", nameof(timestamp));
        _members.Single(member => member.UserId == userId).MarkAsRead(timestamp);
    }

    private void SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaximumNameLength)
            throw new ArgumentException($"Group name must contain 1 to {MaximumNameLength} characters.", nameof(name));
        Name = name.Trim();
    }
}

public sealed class GroupConversationMember
{
    public Guid GroupId { get; private set; }
    public Guid CompanyId { get; private set; }
    public Guid UserId { get; private set; }
    public bool IsMuted { get; private set; }
    public bool IsArchived { get; private set; }
    public long LastReadTimestamp { get; private set; }

    private GroupConversationMember() { }

    internal GroupConversationMember(Guid groupId, Guid companyId, Guid userId)
    {
        GroupId = groupId;
        CompanyId = companyId;
        UserId = userId;
    }

    internal void SetMuted(bool muted) => IsMuted = muted;
    internal void SetArchived(bool archived) => IsArchived = archived;
    internal void MarkAsRead(long timestamp) => LastReadTimestamp = Math.Max(LastReadTimestamp, timestamp);
}
