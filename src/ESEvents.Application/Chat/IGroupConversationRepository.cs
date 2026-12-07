using ESEvents.Domain.Chat;

namespace ESEvents.Application.Chat;

public interface IGroupConversationRepository
{
    Task AddAsync(GroupConversation group, CancellationToken ct = default);
    Task<GroupConversation?> GetAsync(Guid companyId, Guid groupId, CancellationToken ct = default);
    Task<GroupConversation?> GetForUpdateAsync(Guid companyId, Guid groupId, CancellationToken ct = default);
    Task<IReadOnlyList<GroupConversation>> GetForUserAsync(Guid companyId, Guid userId, bool includeArchived = false, CancellationToken ct = default);
}
