using ESEvents.Application.Notifications;
using ESEvents.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace ESEvents.Infrastructure.Persistence;

internal sealed class OutboxRepository(AppDbContext db) : IOutboxRepository
{
    public async Task AddAsync(OutboxMessage message, CancellationToken ct = default) =>
        await db.OutboxMessages.AddAsync(message, ct);

    public async Task CancelPendingForRecipientAsync(
        Guid companyId, Guid recipientUserId, string reason, CancellationToken ct = default)
    {
        var pending = await db.OutboxMessages.FromSql($"""
            SELECT * FROM outbox_messages
            WHERE "CompanyId" = {companyId} AND "RecipientUserId" = {recipientUserId}
                AND "SentAtUtc" IS NULL AND "FailedAtUtc" IS NULL
            ORDER BY "Id"
            FOR UPDATE
            """).ToListAsync(ct);
        foreach (var message in pending)
                if (message.IsPending)
                    message.Cancel(reason, DateTime.UtcNow);
    }
}
