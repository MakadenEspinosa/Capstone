using System.Collections.Concurrent;
using ESEvents.Application.Chat;

namespace ESEvents.Web.Services;

public sealed class ChatCircuitRegistry(ILogger<ChatCircuitRegistry> logger)
{
    private sealed record Registration(
        Guid UserId,
        Guid CompanyId,
        Action<ChatMessageDto> MessageReceived,
        Action<string> MessagesRead,
        Action<string> UserOnline,
        Action<string> UserOffline,
        Action<string> UserTyping,
        Action AccessRevoked,
        Action<GroupMessageDto>? GroupMessageReceived)
    {
        public GroupDeliveryTracker GroupDelivery { get; } = new();
    }

    private sealed class GroupDeliveryTracker
    {
        private readonly HashSet<Guid> received = [];
        private readonly Queue<Guid> order = [];

        public void Deliver(GroupMessageDto message, Action<GroupMessageDto> callback)
        {
            lock (received)
            {
                if (received.Contains(message.Id)) return;
                callback(message);
                received.Add(message.Id);
                order.Enqueue(message.Id);
                if (order.Count > 2000) received.Remove(order.Dequeue());
            }
        }
    }

    private readonly ConcurrentDictionary<Guid, Registration> _registrations = new();

    public IDisposable Subscribe(
        Guid userId,
        Guid companyId,
        Action<ChatMessageDto> messageReceived,
        Action<string> messagesRead,
        Action<string> userOnline,
        Action<string> userOffline,
        Action<string> userTyping,
        Action accessRevoked,
        Action<GroupMessageDto>? groupMessageReceived = null)
    {
        var id = Guid.NewGuid();
        var registration = new Registration(
            userId, companyId, messageReceived, messagesRead, userOnline, userOffline, userTyping, accessRevoked, groupMessageReceived);
        var isFirstConnection = !_registrations.Values.Any(item =>
            item.CompanyId == companyId && item.UserId == userId);
        _registrations[id] = registration;

        if (isFirstConnection)
            PublishPresence(companyId, userId, online: true);

        return new Subscription(this, id);
    }

    public void PublishMessage(ChatMessageDto message)
    {
        foreach (var registration in _registrations.Values.Where(item =>
                     item.CompanyId == message.CompanyId &&
                     (item.UserId == message.SenderId || item.UserId == message.ReceiverId)))
            Notify(() => registration.MessageReceived(message));
    }

    public void PublishTyping(Guid companyId, Guid senderId, Guid recipientId)
    {
        foreach (var registration in _registrations.Values.Where(item =>
                     item.CompanyId == companyId && item.UserId == recipientId))
            Notify(() => registration.UserTyping(senderId.ToString()));
    }

    public bool PublishGroupMessage(GroupMessageDto message, IReadOnlyCollection<Guid> recipients)
    {
        var delivered = true;
        foreach (var registration in _registrations.Values.Where(item =>
                     item.CompanyId == message.CompanyId && recipients.Contains(item.UserId)))
            if (registration.GroupMessageReceived is { } callback)
            {
                try { registration.GroupDelivery.Deliver(message, callback); }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Group message {MessageId} circuit callback failed; will retry.", message.Id);
                    delivered = false;
                }
            }
        return delivered;
    }

    public void PublishMessagesRead(Guid companyId, Guid readerId, Guid senderId)
    {
        foreach (var registration in _registrations.Values.Where(item =>
                     item.CompanyId == companyId &&
                     (item.UserId == readerId || item.UserId == senderId)))
            Notify(() => registration.MessagesRead(readerId.ToString()));
    }

    public IReadOnlyList<Guid> GetOnlineUsers(Guid companyId) =>
        _registrations.Values.Where(item => item.CompanyId == companyId)
            .Select(item => item.UserId)
            .Distinct()
            .ToArray();

    public void Revoke(Guid companyId, Guid userId)
    {
        var matches = _registrations.Where(pair =>
            pair.Value.CompanyId == companyId && pair.Value.UserId == userId).ToArray();
        foreach (var (id, registration) in matches)
        {
            if (_registrations.TryRemove(id, out _))
                Notify(() => registration.AccessRevoked());
        }
        if (matches.Length > 0 &&
            !_registrations.Values.Any(item => item.CompanyId == companyId && item.UserId == userId))
            PublishPresence(companyId, userId, online: false);
    }

    private void Unsubscribe(Guid registrationId)
    {
        if (!_registrations.TryRemove(registrationId, out var registration)) return;
        if (!_registrations.Values.Any(item =>
                item.CompanyId == registration.CompanyId && item.UserId == registration.UserId))
            PublishPresence(registration.CompanyId, registration.UserId, online: false);
    }

    private void PublishPresence(Guid companyId, Guid userId, bool online)
    {
        foreach (var registration in _registrations.Values.Where(item => item.CompanyId == companyId))
        {
            if (online)
                Notify(() => registration.UserOnline(userId.ToString()));
            else
                Notify(() => registration.UserOffline(userId.ToString()));
        }
    }

    // One failing circuit must not break delivery to others or the sender's request.
    private void Notify(Action callback)
    {
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Chat circuit callback failed");
        }
    }

    private sealed class Subscription(ChatCircuitRegistry registry, Guid id) : IDisposable
    {
        public void Dispose() => registry.Unsubscribe(id);
    }
}
