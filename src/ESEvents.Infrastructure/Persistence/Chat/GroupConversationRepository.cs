using ESEvents.Application.Chat;
using ESEvents.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace ESEvents.Infrastructure.Persistence.Chat;

internal sealed class GroupConversationRepository(AppDbContext db) : IGroupConversationRepository
{
    public async Task AddAsync(GroupConversation group, CancellationToken ct = default) =>
        await db.GroupConversations.AddAsync(group, ct);

    public Task<GroupConversation?> GetAsync(Guid companyId, Guid groupId, CancellationToken ct = default) =>
        db.GroupConversations.Include(group => group.Members)
            .FirstOrDefaultAsync(group => group.CompanyId == companyId && group.Id == groupId, ct);

    public async Task<GroupConversation?> GetForUpdateAsync(Guid companyId, Guid groupId, CancellationToken ct = default)
    {
        // Serialize membership changes before loading members so concurrent additions cannot exceed the limit.
        var locked = await db.GroupConversations.FromSql($"""
            SELECT * FROM group_conversations WHERE "CompanyId" = {companyId} AND "Id" = {groupId} FOR UPDATE
            """).ToArrayAsync(ct);
        var group = locked.SingleOrDefault();
        if (group is not null) await db.Entry(group).Collection(item => item.Members).LoadAsync(ct);
        return group;
    }

    public async Task<IReadOnlyList<GroupConversation>> GetForUserAsync(
        Guid companyId, Guid userId, bool includeArchived = false, CancellationToken ct = default) =>
        await db.GroupConversations.Include(group => group.Members)
            .Where(group => group.CompanyId == companyId && !group.IsClosed &&
                group.Members.Any(member => member.UserId == userId && (includeArchived || !member.IsArchived)))
            .OrderBy(group => group.Name).ToArrayAsync(ct);
}
