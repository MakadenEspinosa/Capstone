using ESEvents.Application.Chat;
using ESEvents.Domain.Chat;
using ESEvents.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace ESEvents.Infrastructure.Persistence.Chat;

internal sealed class GroupMessageDispatchRepository(AppDbContext db) : IGroupMessageDispatchRepository
{
    public async Task AddAsync(GroupMessageDispatch message, CancellationToken ct = default)
    {
        await db.GroupMessageDispatches.AddAsync(message, ct);
        // Detect a reused ID across groups without exposing the other group's contents.
        if (await db.GroupMessageDispatches.AsNoTracking().AnyAsync(item => item.Id == message.Id, ct))
            throw new DomainConflictException("This message ID has already been used.");
    }

    public Task<GroupMessageDispatch?> GetAsync(Guid companyId, Guid groupId, Guid messageId, CancellationToken ct = default) =>
        db.GroupMessageDispatches.FirstOrDefaultAsync(item =>
            item.CompanyId == companyId && item.GroupId == groupId && item.Id == messageId, ct);

    public async Task<GroupMessageDispatch?> GetForUpdateAsync(Guid companyId, Guid groupId, Guid messageId, CancellationToken ct = default)
    {
        var message = (await db.GroupMessageDispatches.FromSql($"""
            SELECT * FROM group_message_dispatches
            WHERE "CompanyId" = {companyId} AND "GroupId" = {groupId} AND "Id" = {messageId}
            FOR UPDATE
            """).ToArrayAsync(ct)).SingleOrDefault();
        // A notification acknowledgement uses a second transaction in the same scope.
        if (message is not null) await db.Entry(message).ReloadAsync(ct);
        return message;
    }

    public Task<bool> HasEarlierPendingAsync(GroupMessageDispatch message, CancellationToken ct = default) =>
        db.GroupMessageDispatches.AnyAsync(item => item.CompanyId == message.CompanyId && item.GroupId == message.GroupId &&
            item.Status == GroupMessageStatus.Pending && item.Timestamp < message.Timestamp, ct);

    public async Task<IReadOnlyList<GroupMessageDispatch>> GetDueAsync(DateTime nowUtc, int limit, CancellationToken ct = default)
    {
        var cutoff = nowUtc.AddDays(-30);
        return await db.GroupMessageDispatches.AsNoTracking()
            .Where(item => (item.NextAttemptAtUtc <= nowUtc || item.CreatedAtUtc <= cutoff) &&
                (item.Status == GroupMessageStatus.Saved && !item.DeliveryCompleted ||
                 item.Status == GroupMessageStatus.Pending && !db.GroupMessageDispatches.Any(earlier =>
                     earlier.CompanyId == item.CompanyId && earlier.GroupId == item.GroupId &&
                     earlier.Status == GroupMessageStatus.Pending && earlier.Timestamp < item.Timestamp)))
            .OrderBy(item => item.NextAttemptAtUtc).ThenBy(item => item.Timestamp).Take(limit).ToArrayAsync(ct);
    }

    public async Task DeleteExpiredReceiptsAsync(DateTime cutoffUtc, CancellationToken ct = default) =>
        await db.GroupMessageDispatches.Where(item => item.CreatedAtUtc <= cutoffUtc &&
            (item.DeliveryCompleted || item.Status == GroupMessageStatus.Failed)).ExecuteDeleteAsync(ct);
}
