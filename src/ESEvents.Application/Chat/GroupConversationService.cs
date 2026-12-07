using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;

namespace ESEvents.Application.Chat;

public sealed class GroupConversationService(
    IGroupConversationRepository groups,
    ICompanyRepository companies,
    IUnitOfWork unitOfWork) : IGroupConversationService
{
    public async Task<GroupConversationDto> CreateAsync(Guid companyId, Guid requesterId, string name,
        IReadOnlyList<Guid> otherUserIds, CancellationToken ct = default)
    {
        var group = GroupConversation.Create(companyId, requesterId, name, otherUserIds);
        await unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockCompanyMembersAsync(companyId, group.Members.Select(member => member.UserId).ToArray(), token);
            await groups.AddAsync(group, token);
            await unitOfWork.SaveChangesAsync(token);
        }, ct);
        return await ToDtoAsync(group, requesterId, ct);
    }

    public async Task<GroupConversationDto> GetAsync(
        Guid companyId, Guid requesterId, Guid groupId, CancellationToken ct = default)
    {
        await EnsureCompanyMemberAsync(companyId, requesterId, ct);
        var group = await groups.GetAsync(companyId, groupId, ct)
            ?? throw new KeyNotFoundException("Group was not found.");
        EnsureGroupMember(group, requesterId);
        return await ToDtoAsync(group, requesterId, ct);
    }

    public async Task<IReadOnlyList<GroupConversationDto>> GetForUserAsync(
        Guid companyId, Guid requesterId, bool includeArchived = false, CancellationToken ct = default)
    {
        await EnsureCompanyMemberAsync(companyId, requesterId, ct);
        var found = await groups.GetForUserAsync(companyId, requesterId, includeArchived, ct);
        var result = new List<GroupConversationDto>();
        foreach (var group in found)
        {
            EnsureGroupMember(group, requesterId);
            result.Add(await ToDtoAsync(group, requesterId, ct));
        }
        return result;
    }

    public Task RenameAsync(Guid companyId, Guid requesterId, Guid groupId, string name, CancellationToken ct = default) =>
        ChangeAsync(companyId, requesterId, groupId, [requesterId], group => group.Rename(requesterId, name), ct);

    public Task AddMemberAsync(Guid companyId, Guid requesterId, Guid groupId, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(companyId, requesterId, groupId, [requesterId, userId], group => group.AddMember(requesterId, userId), ct);

    public Task RemoveMemberAsync(Guid companyId, Guid requesterId, Guid groupId, Guid userId, CancellationToken ct = default) =>
        ChangeAsync(companyId, requesterId, groupId, [requesterId], group => group.RemoveMember(requesterId, userId), ct);

    public Task SetMutedAsync(Guid companyId, Guid requesterId, Guid groupId, bool muted, CancellationToken ct = default) =>
        ChangeAsync(companyId, requesterId, groupId, [requesterId], group => group.SetMuted(requesterId, muted), ct);

    public Task SetArchivedAsync(Guid companyId, Guid requesterId, Guid groupId, bool archived, CancellationToken ct = default) =>
        ChangeAsync(companyId, requesterId, groupId, [requesterId], group => group.SetArchived(requesterId, archived), ct);

    private Task ChangeAsync(Guid companyId, Guid requesterId, Guid groupId, IReadOnlyCollection<Guid> requiredUsers,
        Action<GroupConversation> change, CancellationToken ct) =>
        unitOfWork.ExecuteInTransactionAsync(async token =>
        {
            await LockCompanyMembersAsync(companyId, requiredUsers, token);
            var group = await groups.GetForUpdateAsync(companyId, groupId, token)
                ?? throw new KeyNotFoundException("Group was not found.");
            EnsureGroupMember(group, requesterId);
            change(group);
            await unitOfWork.SaveChangesAsync(token);
        }, ct);

    private async Task LockCompanyMembersAsync(Guid companyId, IReadOnlyCollection<Guid> users, CancellationToken ct)
    {
        var required = users.Distinct().Order().ToArray();
        var locked = await companies.LockMembersForShareAsync(companyId, required, ct);
        if (locked.Count != required.Length)
            throw new UnauthorizedAccessException("All participants must be active members of the same company.");
        foreach (var userId in required) await EnsureCompanyMemberAsync(companyId, userId, ct);
    }

    private async Task EnsureCompanyMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        var memberships = await companies.GetForUserAsync(userId, ct);
        if (memberships.Count != 1 || memberships[0].Id != companyId ||
            !await companies.IsMemberAsync(companyId, userId, ct))
            throw new UnauthorizedAccessException("An active membership in this company is required.");
    }

    private static void EnsureGroupMember(GroupConversation group, Guid userId)
    {
        if (group.IsClosed || !group.Members.Any(member => member.UserId == userId))
            throw new UnauthorizedAccessException("Active group membership is required.");
    }

    private async Task<GroupConversationDto> ToDtoAsync(GroupConversation group, Guid userId, CancellationToken ct)
    {
        var names = await companies.GetActiveMembersAsync(group.CompanyId, Guid.Empty, ct);
        var members = group.Members.Select(member =>
        {
            var user = names.FirstOrDefault(item => item.UserId == member.UserId)
                ?? throw new InvalidOperationException("Group membership contains an inactive company account.");
            return new GroupMemberDto(member.UserId, $"{user.FirstName} {user.LastName}".Trim());
        }).ToArray();
        var own = group.Members.Single(member => member.UserId == userId);
        return new GroupConversationDto(group.Id, group.CompanyId, group.Name, members, own.IsMuted, own.IsArchived, group.LastMessageTimestamp);
    }
}
