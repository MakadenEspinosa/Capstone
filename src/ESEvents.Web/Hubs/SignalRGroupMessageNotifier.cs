using ESEvents.Application.Chat;
using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Web.Services;
using Microsoft.AspNetCore.SignalR;

namespace ESEvents.Web.Hubs;

public sealed class SignalRGroupMessageNotifier(
    IHubContext<ChatHub> hub,
    ChatCircuitRegistry circuits,
    IServiceScopeFactory scopes,
    ILogger<SignalRGroupMessageNotifier> logger) : IGroupMessageNotifier
{
    public async Task MessageSentAsync(GroupMessageDto message, IReadOnlyList<Guid> recipients, CancellationToken ct = default)
    {
        // Fresh tracked state is required after the send transaction commits.
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var companies = services.GetRequiredService<ICompanyRepository>();
        var groups = services.GetRequiredService<IGroupConversationRepository>();
        var work = services.GetRequiredService<IUnitOfWork>();
        await work.ExecuteInTransactionAsync(async token =>
        {
            var locked = await companies.LockMembersForShareAsync(message.CompanyId, recipients.ToArray(), token);
            var group = await groups.GetForUpdateAsync(message.CompanyId, message.GroupId, token);
            if (group is null || group.IsClosed)
            {
                logger.LogInformation("Group {GroupId} closed before delivery of saved message {MessageId}", message.GroupId, message.Id);
                return;
            }
            var active = await companies.GetActiveMembersAsync(message.CompanyId, Guid.Empty, token);
            var eligible = locked.Where(id => group.Members.Any(member => member.UserId == id) &&
                active.Any(user => user.UserId == id)).ToArray();
            if (eligible.Length == 0)
            {
                logger.LogInformation("No eligible recipients remain for saved group message {MessageId}", message.Id);
                return;
            }
            // Removal uses the same locks and cannot complete ahead of this dispatch.
            await hub.Clients.Groups(eligible.Select(ChatHub.UserGroup).ToArray())
                .SendAsync("GroupMessageReceived", message, token);
            if (!circuits.PublishGroupMessage(message, eligible))
                throw new InvalidOperationException("A group message circuit callback failed; notification must be retried.");
        }, ct);
    }
}
