namespace ESEvents.Application.Chat;

public sealed record GroupMemberDto(Guid UserId, string Name);
public sealed record GroupConversationDto(Guid Id, Guid CompanyId, string Name,
    IReadOnlyList<GroupMemberDto> Members, bool IsMuted, bool IsArchived, long LastMessageTimestamp = 0);

public interface IGroupConversationService
{
    Task<GroupConversationDto> CreateAsync(Guid companyId, Guid requesterId, string name,
        IReadOnlyList<Guid> otherUserIds, CancellationToken ct = default);
    Task<GroupConversationDto> GetAsync(Guid companyId, Guid requesterId, Guid groupId, CancellationToken ct = default);
    Task<IReadOnlyList<GroupConversationDto>> GetForUserAsync(Guid companyId, Guid requesterId, bool includeArchived = false, CancellationToken ct = default);
    Task RenameAsync(Guid companyId, Guid requesterId, Guid groupId, string name, CancellationToken ct = default);
    Task AddMemberAsync(Guid companyId, Guid requesterId, Guid groupId, Guid userId, CancellationToken ct = default);
    Task RemoveMemberAsync(Guid companyId, Guid requesterId, Guid groupId, Guid userId, CancellationToken ct = default);
    Task SetMutedAsync(Guid companyId, Guid requesterId, Guid groupId, bool muted, CancellationToken ct = default);
    Task SetArchivedAsync(Guid companyId, Guid requesterId, Guid groupId, bool archived, CancellationToken ct = default);
}
