using System.Collections.Concurrent;
using System.Security.Claims;
using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Domain.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace ESEvents.Web.Hubs;

[Authorize]
public sealed class ChatHub(
    IChatService chat,
    IGroupMessageService groupMessages,
    ICompanyService companies,
    ILogger<ChatHub> logger) : Hub
{
    private const string CompanyIdsKey = "chat-company-ids";
    private static readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>>> CompanyConnections = new();

    public static string UserGroup(Guid userId) => $"chat-user:{userId:D}";
    public static string CompanyGroup(Guid companyId) => $"chat-company:{companyId:D}";

    public static IReadOnlyList<string> GetConnections(Guid companyId, Guid userId) =>
        CompanyConnections.TryGetValue(companyId, out var users) &&
        users.TryGetValue(userId, out var connections)
            ? connections.Keys.ToArray()
            : Array.Empty<string>();

    public static void ForgetConnections(Guid companyId, Guid userId)
    {
        if (!CompanyConnections.TryGetValue(companyId, out var users)) return;
        users.TryRemove(userId, out _);
        if (users.IsEmpty) CompanyConnections.TryRemove(companyId, out _);
    }

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        var companyIds = await companies.GetCompanyIdsForUserAsync(userId, Context.ConnectionAborted);
        var joinedCompanyIds = new List<Guid>();
        if (companyIds.Count == 1)
        {
            var companyId = companyIds[0];
            if (await companies.IsMemberAsync(companyId, userId, Context.ConnectionAborted))
            {
                var users = CompanyConnections.GetOrAdd(
                    companyId, _ => new ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>>());
                var connections = users.GetOrAdd(userId, _ => new ConcurrentDictionary<string, byte>());
                var isFirstConnection = connections.IsEmpty;
                connections.TryAdd(Context.ConnectionId, 0);
                await Groups.AddToGroupAsync(Context.ConnectionId, CompanyGroup(companyId));
                await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));
                if (!await companies.IsMemberAsync(companyId, userId, Context.ConnectionAborted))
                {
                    await Groups.RemoveFromGroupAsync(Context.ConnectionId, CompanyGroup(companyId), Context.ConnectionAborted);
                    await Groups.RemoveFromGroupAsync(Context.ConnectionId, UserGroup(userId), Context.ConnectionAborted);
                    connections.TryRemove(Context.ConnectionId, out _);
                    if (connections.IsEmpty) users.TryRemove(userId, out _);
                    if (users.IsEmpty) CompanyConnections.TryRemove(companyId, out _);
                }
                else
                {
                    joinedCompanyIds.Add(companyId);
                    if (isFirstConnection)
                        await Clients.Group(CompanyGroup(companyId)).SendAsync("UserOnline", userId, Context.ConnectionAborted);
                }
            }
        }
        else
        {
            Context.Items[CompanyIdsKey] = Array.Empty<Guid>();
        }
        Context.Items[CompanyIdsKey] = joinedCompanyIds;

        logger.LogInformation("Chat connection {ConnectionId} opened for user {UserId}", Context.ConnectionId, userId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (TryGetUserId(out var userId) && Context.Items[CompanyIdsKey] is IReadOnlyList<Guid> companyIds)
        {
            foreach (var companyId in companyIds)
            {
                if (!CompanyConnections.TryGetValue(companyId, out var users) ||
                    !users.TryGetValue(userId, out var connections))
                    continue;

                connections.TryRemove(Context.ConnectionId, out _);
                if (connections.IsEmpty)
                {
                    users.TryRemove(userId, out _);
                    await Clients.Group(CompanyGroup(companyId)).SendAsync("UserOffline", userId);
                }
                if (users.IsEmpty) CompanyConnections.TryRemove(companyId, out _);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<ChatMessageDto> SendMessageAsync(
        Guid companyId, Guid receiverId, string content, CancellationToken cancellationToken = default)
    {
        try
        {
            return await chat.SendMessageAsync(companyId, GetUserId(), receiverId, content, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            throw new HubException("Chat is limited to active members of the same company.");
        }
        catch (ArgumentException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public async Task MarkAsReadAsync(
        Guid companyId, Guid senderId, CancellationToken cancellationToken = default)
    {
        try
        {
            await chat.MarkAsReadAsync(companyId, GetUserId(), senderId, cancellationToken);
        }
        catch (UnauthorizedAccessException)
        {
            throw new HubException("You are not authorized to read this conversation.");
        }
    }

    public async Task<GroupMessageSendResult> SendGroupMessageAsync(
        Guid companyId, Guid groupId, Guid messageId, string content, CancellationToken cancellationToken = default)
    {
        try
        {
            return await groupMessages.SendAsync(companyId, groupId, GetUserId(), messageId, content, cancellationToken);
        }
        catch (UnauthorizedAccessException) { throw new HubException("Active group membership is required."); }
        catch (ArgumentException exception) { throw new HubException(exception.Message); }
        catch (KeyNotFoundException) { throw new HubException("Group was not found."); }
        catch (DomainConflictException) { throw new HubException("This message ID has already been used."); }
    }

    public async Task<GroupMessageSendResult> GetGroupSendStatusAsync(
        Guid companyId, Guid groupId, Guid messageId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await groupMessages.GetSendStatusAsync(companyId, groupId, GetUserId(), messageId, cancellationToken);
        }
        catch (UnauthorizedAccessException) { throw new HubException("Active group membership and send ownership are required."); }
        catch (KeyNotFoundException) { throw new HubException("Message send was not found."); }
    }

    public async Task MarkGroupAsReadAsync(
        Guid companyId, Guid groupId, long timestamp, CancellationToken cancellationToken = default)
    {
        try
        {
            await groupMessages.MarkAsReadAsync(companyId, groupId, GetUserId(), timestamp, cancellationToken);
        }
        catch (UnauthorizedAccessException) { throw new HubException("Active group membership is required."); }
        catch (ArgumentException exception) { throw new HubException(exception.Message); }
        catch (KeyNotFoundException) { throw new HubException("Group was not found."); }
    }

    public async Task TypingAsync(
        Guid companyId, Guid recipientId, CancellationToken cancellationToken = default)
    {
        var senderId = GetUserId();
        if (!await IsOnlyCompanyMemberAsync(companyId, senderId, cancellationToken) ||
            !await IsOnlyCompanyMemberAsync(companyId, recipientId, cancellationToken))
            throw new HubException("Chat is limited to active members of the same company.");

        await Clients.Group(UserGroup(recipientId))
            .SendAsync("UserTyping", senderId, cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> GetOnlineUsersAsync(
        Guid companyId, CancellationToken cancellationToken = default)
    {
        if (!await IsOnlyCompanyMemberAsync(companyId, GetUserId(), cancellationToken))
            throw new HubException("You are not a member of this company.");

        if (!CompanyConnections.TryGetValue(companyId, out var users))
            return Array.Empty<Guid>();
        var members = await companies.GetMembersAsync(companyId, GetUserId(), cancellationToken);
        var activeIds = members.Select(member => member.UserId).Append(GetUserId()).ToHashSet();
        return users.Keys.Where(activeIds.Contains).ToArray();
    }

    public async Task<bool> IsUserOnlineAsync(
        Guid companyId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await IsOnlyCompanyMemberAsync(companyId, GetUserId(), cancellationToken) ||
            !await IsOnlyCompanyMemberAsync(companyId, userId, cancellationToken))
            throw new HubException("You are not authorized to view this user's presence.");

        return CompanyConnections.TryGetValue(companyId, out var users) && users.ContainsKey(userId);
    }

    public async Task<Dictionary<Guid, bool>> GetUsersOnlineStatusAsync(
        Guid companyId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        if (!await IsOnlyCompanyMemberAsync(companyId, GetUserId(), cancellationToken))
            throw new HubException("You are not a member of this company.");

        var members = await companies.GetMembersAsync(companyId, GetUserId(), cancellationToken);
        var validIds = members.Select(member => member.UserId).Append(GetUserId()).ToHashSet();
        if (userIds.Any(userId => !validIds.Contains(userId)))
            throw new HubException("Presence can only be checked for members of your company.");

        return userIds.Distinct().ToDictionary(
            userId => userId,
            userId => CompanyConnections.TryGetValue(companyId, out var users) && users.ContainsKey(userId));
    }

    private Guid GetUserId() =>
        TryGetUserId(out var userId) ? userId : throw new HubException("Authenticated user ID is missing.");

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    private async Task<bool> IsOnlyCompanyMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        var companyIds = await companies.GetCompanyIdsForUserAsync(userId, ct);
        return companyIds.Count == 1 && companyIds[0] == companyId &&
            await companies.IsMemberAsync(companyId, userId, ct);
    }
}
