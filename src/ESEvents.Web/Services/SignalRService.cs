using ESEvents.Application.Chat;
using ESEvents.Application.Companies;

namespace ESEvents.Web.Services;

public sealed class SignalRService(
    ChatCircuitRegistry circuits,
    IServiceScopeFactory scopeFactory,
    ILogger<SignalRService> logger) : ISignalRService, IAsyncDisposable
{
    private IDisposable? _subscription;
    private Guid _userId;
    private Guid _companyId;
    private bool _reconnectOnCircuitUp;

    public bool IsConnected => _subscription is not null;
    public event Action<bool>? OnConnectionStateChanged;
    public event Action<ChatMessageDto>? OnMessageReceived;
    public event Action<GroupMessageDto>? OnGroupMessageReceived;
    public event Action<string>? OnMessagesRead;
    public event Action<string>? OnUserOnline;
    public event Action<string>? OnUserOffline;
    public event Action<string>? OnUserTyping;
    public event Action<ReadReceiptDto>? OnMessageRead;

    public async Task ConnectAsync(Guid userId, Guid companyId)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var companies = scope.ServiceProvider.GetRequiredService<ICompanyService>();
        var companyIds = await companies.GetCompanyIdsForUserAsync(userId);
        if (companyIds.Count != 1 || companyIds[0] != companyId ||
            !await companies.IsMemberAsync(companyId, userId))
            throw new UnauthorizedAccessException("You are not a member of this company.");

        if (IsConnected && _userId == userId && _companyId == companyId) return;
        await DisconnectAsync();
        _userId = userId;
        _companyId = companyId;
        _subscription = circuits.Subscribe(
            userId,
            companyId,
            message => OnMessageReceived?.Invoke(message),
            readerId => OnMessagesRead?.Invoke(readerId),
            userIdValue => OnUserOnline?.Invoke(userIdValue),
            userIdValue => OnUserOffline?.Invoke(userIdValue),
            userIdValue => OnUserTyping?.Invoke(userIdValue),
            HandleAccessRevoked,
            message => OnGroupMessageReceived?.Invoke(message));
        OnConnectionStateChanged?.Invoke(true);
    }

    public Task DisconnectAsync() => DisconnectAsync(clearReconnect: true);

    public async Task OnCircuitConnectionDownAsync()
    {
        _reconnectOnCircuitUp |= IsConnected;
        await DisconnectAsync(clearReconnect: false);
    }

    public async Task OnCircuitConnectionUpAsync()
    {
        if (!_reconnectOnCircuitUp) return;

        _reconnectOnCircuitUp = false;
        await ConnectAsync(_userId, _companyId);
    }

    private Task DisconnectAsync(bool clearReconnect)
    {
        if (clearReconnect)
            _reconnectOnCircuitUp = false;

        if (_subscription is null) return Task.CompletedTask;
        _subscription.Dispose();
        _subscription = null;
        OnConnectionStateChanged?.Invoke(false);
        return Task.CompletedTask;
    }

    private void HandleAccessRevoked()
    {
        _reconnectOnCircuitUp = false;
        _subscription = null;
        OnConnectionStateChanged?.Invoke(false);
    }

    public async Task ReconnectAsync(Guid userId, Guid companyId)
    {
        await DisconnectAsync();
        await ConnectAsync(userId, companyId);
    }

    public async Task SendMessageAsync(Guid companyId, Guid receiverId, string content)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
        await chat.SendMessageAsync(companyId, _userId, receiverId, content);
    }

    public async Task MarkAsReadAsync(Guid companyId, Guid senderId)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        var chat = scope.ServiceProvider.GetRequiredService<IChatService>();
        await chat.MarkAsReadAsync(companyId, _userId, senderId);
    }

    public async Task<GroupMessageSendResult> SendGroupMessageAsync(Guid companyId, Guid groupId, Guid messageId, string content)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IGroupMessageService>()
            .SendAsync(companyId, groupId, _userId, messageId, content);
    }

    public async Task<GroupMessageSendResult> GetGroupSendStatusAsync(Guid companyId, Guid groupId, Guid messageId)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IGroupMessageService>()
            .GetSendStatusAsync(companyId, groupId, _userId, messageId);
    }

    public async Task MarkGroupAsReadAsync(Guid companyId, Guid groupId, long timestamp)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IGroupMessageService>()
            .MarkAsReadAsync(companyId, groupId, _userId, timestamp);
    }

    public async Task BroadcastTypingAsync(Guid companyId, Guid receiverId)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        var companies = scope.ServiceProvider.GetRequiredService<ICompanyService>();
        if (!await companies.IsMemberAsync(companyId, receiverId))
            throw new UnauthorizedAccessException("Recipient is not a member of this company.");
        var notifier = scope.ServiceProvider.GetRequiredService<IChatNotifier>();
        await notifier.UserTypingAsync(companyId, _userId, receiverId);
    }

    public async Task<List<Guid>> GetOnlineUsersAsync(Guid companyId)
    {
        EnsureConnected(companyId);
        return circuits.GetOnlineUsers(companyId).ToList();
    }

    public async Task<bool> IsUserOnlineAsync(Guid companyId, Guid userId)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        var companies = scope.ServiceProvider.GetRequiredService<ICompanyService>();
        if (!await companies.IsMemberAsync(companyId, userId))
            throw new UnauthorizedAccessException("Presence is limited to company members.");
        return circuits.GetOnlineUsers(companyId).Contains(userId);
    }

    public async Task<Dictionary<Guid, bool>> GetUsersOnlineStatusAsync(Guid companyId, List<Guid> userIds)
    {
        EnsureConnected(companyId);
        await using var scope = scopeFactory.CreateAsyncScope();
        var companies = scope.ServiceProvider.GetRequiredService<ICompanyService>();
        var members = await companies.GetMembersAsync(companyId, _userId);
        var allowedIds = members.Select(member => member.UserId).Append(_userId).ToHashSet();
        if (userIds.Any(userId => !allowedIds.Contains(userId)))
            throw new UnauthorizedAccessException("Presence is limited to company members.");

        var online = circuits.GetOnlineUsers(companyId).ToHashSet();
        return userIds.Distinct().ToDictionary(userId => userId, online.Contains);
    }

    private void EnsureConnected(Guid companyId)
    {
        if (!IsConnected) throw new InvalidOperationException("Chat connection is not active.");
        if (_companyId != companyId) throw new InvalidOperationException("Chat connection is for another company.");
    }

    public async ValueTask DisposeAsync()
    {
        logger.LogDebug("Disposing chat circuit for user {UserId}", _userId);
        // The owning DI scope is being torn down, so subscribers (components, snackbars) can no
        // longer resolve services; release the subscription without raising state changes.
        _reconnectOnCircuitUp = false;
        OnConnectionStateChanged = null;
        await DisconnectAsync();
    }
}
