using ESEvents.Application.Companies;
using ESEvents.Web.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace ESEvents.Web.Services;

public sealed class SignalRCompanyAccessRevoker(
    IHubContext<ChatHub> hub,
    ChatCircuitRegistry circuits,
    CallCoordinator calls) : ICompanyAccessRevoker
{
    public async Task RevokeAsync(Guid companyId, Guid userId, CancellationToken ct = default)
    {
        calls.Revoke(companyId, userId);
        var connections = ChatHub.GetConnections(companyId, userId);
        if (connections.Count > 0)
            await hub.Clients.Group(ChatHub.CompanyGroup(companyId)).SendAsync("UserOffline", userId, ct);

        foreach (var connectionId in connections)
        {
            await hub.Groups.RemoveFromGroupAsync(connectionId, ChatHub.CompanyGroup(companyId), ct);
            await hub.Groups.RemoveFromGroupAsync(connectionId, ChatHub.UserGroup(userId), ct);
            await hub.Clients.Client(connectionId).SendAsync("CompanyAccessRevoked", ct);
        }
        ChatHub.ForgetConnections(companyId, userId);
        circuits.Revoke(companyId, userId);
    }
}
