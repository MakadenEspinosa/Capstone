using ESEvents.Application.Chat;
using ESEvents.Domain.Chat;
using Microsoft.EntityFrameworkCore;

namespace ESEvents.Infrastructure.Persistence.Chat;

public sealed class ChatAttachmentRepository(AppDbContext db) : IChatAttachmentRepository
{
    public Task<ChatAttachment?> GetAsync(Guid id, CancellationToken ct = default) =>
        db.ChatAttachments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);

    public Task<ChatAttachment?> GetForUpdateAsync(Guid id, CancellationToken ct = default) =>
        db.ChatAttachments.FromSqlInterpolated($"SELECT * FROM chat_attachments WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlySet<Guid>> GetMessageIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        (await db.ChatAttachments.AsNoTracking().Where(item => ids.Contains(item.Id) &&
            item.IsUploaded && item.MessageTimestamp != null && item.ExpiresAtUtc > DateTime.UtcNow)
            .Select(item => item.Id).ToListAsync(ct)).ToHashSet();

    public async Task AddAsync(ChatAttachment attachment, CancellationToken ct = default) =>
        await db.ChatAttachments.AddAsync(attachment, ct);

    public async Task<IReadOnlyList<Guid>> GetExpiredIdsAsync(DateTime nowUtc, int limit, CancellationToken ct = default) =>
        await db.ChatAttachments.AsNoTracking().Where(item => item.ExpiresAtUtc <= nowUtc)
            .OrderBy(item => item.ExpiresAtUtc).Take(limit).Select(item => item.Id).ToListAsync(ct);

    public void Remove(ChatAttachment attachment) => db.ChatAttachments.Remove(attachment);
}
