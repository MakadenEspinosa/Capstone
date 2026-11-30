using ESEvents.Domain.Companies;
using ESEvents.Domain.Common;
using ESEvents.Application.Abstractions;
using ESEvents.Application.Departments;
using ESEvents.Application.Events;
using ESEvents.Application.Notifications;
using ESEvents.Domain.Events;
using System.Security.Cryptography;
using System.Text;

namespace ESEvents.Application.Companies;

public sealed class CompanyService : ICompanyService
{
    private readonly ICompanyRepository companies;
    private readonly IEventRepository? events;
    private readonly IDepartmentRepository? departments;
    private readonly IOutboxRepository? outbox;
    private readonly IUnitOfWork? uow;
    private readonly ICompanyAccessRevoker? accessRevoker;

    public CompanyService(ICompanyRepository companies) => this.companies = companies;

    public CompanyService(ICompanyRepository companies, IEventRepository events, IDepartmentRepository departments,
        IOutboxRepository outbox, IUnitOfWork uow, ICompanyAccessRevoker accessRevoker)
    {
        this.companies = companies;
        this.events = events;
        this.departments = departments;
        this.outbox = outbox;
        this.uow = uow;
        this.accessRevoker = accessRevoker;
    }

    public async Task<CompanyDto> CreateAsync(string name, Guid creatorId, CancellationToken ct = default)
    {
        if (creatorId == Guid.Empty) throw new DomainException("A company creator is required.");
        if (!await companies.IsActiveUserAsync(creatorId, ct))
            throw new UnauthorizedAccessException("Only an active user can create a company.");
        if ((await companies.GetForUserAsync(creatorId, ct)).Count != 0)
            throw new DomainConflictException("You are already assigned to a company.");

        var company = Company.Create(name);
        if (await companies.NameExistsAsync(company.NormalizedName, ct))
            throw new DomainConflictException("A company with this name already exists.");
        company.AddMember(creatorId, CompanyRole.Owner);
        await companies.AddAsync(company, ct);
        await companies.SaveChangesAsync(ct);
        return ToDto(company);
    }

    public async Task<IReadOnlyList<CompanyDto>> GetForUserAsync(Guid userId, CancellationToken ct = default) =>
        (await companies.GetForUserAsync(userId, ct))
            .Select(company => ToDto(company) with
            {
                CurrentUserRole = company.Members.Single(member => member.UserId == userId).Role.ToString()
            }).ToArray();

    public async Task<CompanyDto?> GetAsync(Guid companyId, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureMemberAsync(companyId, requesterId, ct);
        var company = await companies.GetByIdAsync(companyId, ct);
        return company is null ? null : ToDto(company);
    }

    public async Task<IReadOnlyList<CompanyMemberDto>> GetMembersAsync(
        Guid companyId, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureMemberAsync(companyId, requesterId, ct);
        return await companies.GetActiveMembersAsync(companyId, requesterId, ct);
    }

    public async Task<CompanyDto?> AddMemberAsync(Guid companyId, Guid userId, Guid requesterId, CancellationToken ct = default)
    {
        var company = await EnsureManagerAsync(companyId, requesterId, false, ct);
        if (!await companies.IsActiveUserAsync(userId, ct))
            throw new DomainException("Only active users can be added to a company.");
        if ((await companies.GetForUserAsync(userId, ct)).Count != 0)
            throw new DomainConflictException("The user is already assigned to a company.");

        company.AddMember(userId);
        await companies.SaveChangesAsync(ct);
        return ToDto(company);
    }

    public async Task<IReadOnlyList<MemberRemovalRequirement>> GetMemberRemovalRequirementsAsync(
        Guid companyId, Guid userId, Guid requesterId, CancellationToken ct = default)
    {
        await EnsureManagerAsync(companyId, requesterId, false, ct);
        EnsureRemovalConfigured();
        await EnsureCanRemoveRoleAsync(companyId, userId, requesterId, ct);
        var members = await companies.GetActiveMembersAsync(companyId, userId, ct);
        var memberById = members.ToDictionary(member => member.UserId);
        var affected = await events!.GetForCompanyAndParticipantAsync(companyId, userId, ct);
        return affected.Where(item => item.Participants.Any(p => p.UserId == userId && p.Role == EventRole.Organizer) &&
                !item.Participants.Any(p => p.UserId != userId && p.Role == EventRole.Organizer))
            .Select(item => new MemberRemovalRequirement(item.Id, item.Title, item.StartsAtUtc,
                item.Participants.Where(p => p.UserId != userId && memberById.ContainsKey(p.UserId))
                    .Select(p => memberById[p.UserId]).DistinctBy(member => member.UserId).ToArray()))
            .ToArray();
    }

    public async Task<CompanyDto?> RemoveMemberAsync(
        Guid companyId, Guid userId, Guid requesterId,
        IReadOnlyList<EventOrganizerReplacement> replacements, CancellationToken ct = default)
    {
        await EnsureManagerAsync(companyId, requesterId, false, ct);
        EnsureRemovalConfigured();
        CompanyDto? result = null;
        await uow!.ExecuteInTransactionAsync(async token =>
        {
            await outbox!.CancelPendingForRecipientAsync(
                companyId, userId, "Canceled: recipient was removed from the company.", token);
            await companies.LockMemberForRemovalAsync(companyId, userId, token);
            await companies.LockMembersForShareAsync(companyId, [requesterId], token);
            var company = await EnsureManagerAsync(companyId, requesterId, false, token);
            await EnsureCanRemoveRoleAsync(companyId, userId, requesterId, token);
            var affected = await events!.GetForCompanyAndParticipantAsync(companyId, userId, token);
            var required = affected.Where(item => item.Participants.Any(p => p.UserId == userId && p.Role == EventRole.Organizer) &&
                    !item.Participants.Any(p => p.UserId != userId && p.Role == EventRole.Organizer))
                .ToDictionary(item => item.Id);
            var selected = replacements.ToDictionary(item => item.EventId, item => item.UserId);
            if (selected.Count != required.Count || required.Keys.Any(id => !selected.ContainsKey(id)))
                throw new DomainConflictException("Choose a replacement organizer for every event where this member is the sole organizer.");

            var members = await companies.GetActiveMembersAsync(companyId, userId, token);
            var activeMemberIds = members.Select(member => member.UserId).ToHashSet();
            foreach (var (eventId, replacementId) in selected)
            {
                if (!required.TryGetValue(eventId, out var item))
                    throw new DomainException("A replacement was supplied for an event that does not require one.");
                if (!activeMemberIds.Contains(replacementId) ||
                    !item.Participants.Any(p => p.UserId == replacementId))
                    throw new DomainException("Replacement organizers must be active company members who already participate in the event.");
                item.ChangeParticipantRole(replacementId, EventRole.Organizer);
            }

            foreach (var item in affected)
                item.RemoveParticipant(userId);
            foreach (var department in await departments!.GetForUserAsync(userId, token))
                if (department.CompanyId == companyId)
                    department.RemoveMember(userId);

            await accessRevoker!.RevokeAsync(companyId, userId, token);
            company.RemoveMember(userId);
            await companies.SaveChangesAsync(token);
            await uow.SaveChangesAsync(token);
            result = ToDto(company);
        }, ct);
        await accessRevoker!.RevokeAsync(companyId, userId, ct);
        return result;
    }

    public async Task<IReadOnlyList<Guid>> GetCompanyIdsForUserAsync(Guid userId, CancellationToken ct = default) =>
        (await companies.GetForUserAsync(userId, ct)).Select(company => company.Id).ToArray();

    public Task<bool> IsMemberAsync(Guid companyId, Guid userId, CancellationToken ct = default) =>
        companies.IsMemberAsync(companyId, userId, ct);

    public async Task<CompanyDto> JoinAsync(string code, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != 64 || !code.Trim().All(Uri.IsHexDigit))
            throw new DomainException("The join code is invalid.");
        if (!await companies.IsActiveUserAsync(userId, ct))
            throw new UnauthorizedAccessException("Only an active user can join a company.");
        if ((await companies.GetForUserAsync(userId, ct)).Count != 0)
            throw new DomainConflictException("You are already assigned to a company.");
        var hash = HashCode(code.Trim().ToUpperInvariant());
        var company = await companies.GetByCodeHashAsync(hash, ct)
            ?? throw new DomainException("The join code is invalid.");
        company.AddMember(userId, company.AdminCodeHash == hash ? CompanyRole.Administrator : CompanyRole.Member);
        await companies.SaveChangesAsync(ct);
        return ToDto(company);
    }

    public async Task<string> RotateCodeAsync(Guid companyId, Guid requesterId, bool administratorCode, CancellationToken ct = default)
    {
        var company = await EnsureManagerAsync(companyId, requesterId, administratorCode, ct);
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        company.SetCodeHash(administratorCode ? CompanyRole.Administrator : CompanyRole.Member, HashCode(code));
        await companies.SaveChangesAsync(ct);
        return code;
    }

    public async Task AddByEmailAsync(Guid companyId, Guid requesterId, string email, CancellationToken ct = default)
    {
        await EnsureManagerAsync(companyId, requesterId, false, ct);
        if (string.IsNullOrWhiteSpace(email)) throw new DomainException("An email is required.");
        var userId = await companies.FindActiveUserByEmailAsync(email, ct);
        if (userId is null || (await companies.GetForUserAsync(userId.Value, ct)).Count != 0)
            throw new DomainException("No active unassigned account matches that email.");
        await AddMemberAsync(companyId, userId.Value, requesterId, ct);
    }

    public async Task ChangeRoleAsync(Guid companyId, Guid requesterId, Guid userId, bool administrator, CancellationToken ct = default)
    {
        var company = await EnsureManagerAsync(companyId, requesterId, true, ct);
        company.ChangeRole(userId, administrator ? CompanyRole.Administrator : CompanyRole.Member);
        await companies.SaveChangesAsync(ct);
    }

    public async Task TransferOwnershipAsync(Guid companyId, Guid requesterId, Guid successorId, CancellationToken ct = default)
    {
        var company = await EnsureManagerAsync(companyId, requesterId, true, ct);
        if (!await companies.IsActiveUserAsync(successorId, ct))
            throw new DomainException("The new owner must be an active user.");
        company.TransferOwnership(requesterId, successorId);
        await companies.SaveChangesAsync(ct);
    }

    public async Task RecoverOwnershipAsync(Guid companyId, Guid requesterId, Guid newOwnerId, CancellationToken ct = default)
    {
        if (!await companies.IsPlatformAdministratorAsync(requesterId, ct))
            throw new UnauthorizedAccessException("Platform administrator access is required.");
        var company = await companies.GetByIdAsync(companyId, ct)
            ?? throw new KeyNotFoundException("Company not found.");
        if (!await companies.IsActiveUserAsync(newOwnerId, ct))
            throw new DomainException("The new owner must be an active user.");
        company.RecoverOwnership(newOwnerId);
        await companies.SaveChangesAsync(ct);
    }

    public async Task RecoverLegacyEventAsync(Guid eventId, Guid companyId, Guid requesterId, CancellationToken ct = default)
    {
        await EnsurePlatformAdministratorAsync(requesterId, ct);
        await uow!.ExecuteInTransactionAsync(async token =>
        {
            var company = await companies.GetByIdAsync(companyId, token)
                ?? throw new KeyNotFoundException("Company not found.");
            var item = await events!.GetUnassignedAsync(eventId, token)
                ?? throw new KeyNotFoundException("Unassigned event not found.");
            var participantIds = item.Participants.Select(participant => participant.UserId).Distinct().ToArray();
            var locked = await companies.LockMembersForShareAsync(companyId, participantIds, token);
            if (locked.Count != participantIds.Length)
                throw new DomainConflictException("Every event participant must be an active member of the selected company before recovery.");
            foreach (var participantId in participantIds)
                if (!await companies.IsMemberAsync(companyId, participantId, token))
                    throw new DomainConflictException("Every event participant must be an active member of the selected company before recovery.");
            if (item.DepartmentId is { } departmentId)
            {
                var department = await departments!.GetByIdAsync(departmentId, token);
                if (department?.CompanyId != companyId)
                    throw new DomainConflictException("Assign the event's department to this company first.");
            }
            item.AssignCompany(company.Id);
            await uow.SaveChangesAsync(token);
        }, ct);
    }

    public async Task RecoverLegacyDepartmentAsync(Guid departmentId, Guid companyId, Guid requesterId, CancellationToken ct = default)
    {
        await EnsurePlatformAdministratorAsync(requesterId, ct);
        await uow!.ExecuteInTransactionAsync(async token =>
        {
            var company = await companies.GetByIdAsync(companyId, token)
                ?? throw new KeyNotFoundException("Company not found.");
            var department = await departments!.GetUnassignedAsync(departmentId, token)
                ?? throw new KeyNotFoundException("Unassigned department not found.");
            var memberIds = department.Members.Select(member => member.UserId).Distinct().ToArray();
            var locked = await companies.LockMembersForShareAsync(companyId, memberIds, token);
            if (locked.Count != memberIds.Length)
                throw new DomainConflictException("Every department member must be an active member of the selected company before recovery.");
            foreach (var memberId in memberIds)
                if (!await companies.IsMemberAsync(companyId, memberId, token))
                    throw new DomainConflictException("Every department member must be an active member of the selected company before recovery.");
            if (await departments.NameExistsAsync(companyId, department.NormalizedName, department.Id, token))
                throw new DomainConflictException("A department with this name already exists in the selected company.");
            department.AssignCompany(company.Id);
            await uow.SaveChangesAsync(token);
        }, ct);
    }

    public async Task<IReadOnlyList<CompanyManagementMemberDto>> GetManagementMembersAsync(
        Guid companyId, Guid requesterId, CancellationToken ct = default)
    {
        var company = await EnsureManagerAsync(companyId, requesterId, false, ct);
        var names = await companies.GetActiveMembersAsync(companyId, Guid.Empty, ct);
        return names.Select(user => new CompanyManagementMemberDto(user.UserId, user.FirstName, user.LastName,
            company.Members.Single(m => m.UserId == user.UserId).Role.ToString())).ToArray();
    }

    private async Task<Company> EnsureManagerAsync(Guid companyId, Guid userId, bool ownerOnly, CancellationToken ct)
    {
        await EnsureMemberAsync(companyId, userId, ct);
        var company = await companies.GetByIdAsync(companyId, ct)
            ?? throw new KeyNotFoundException("Company not found.");
        var role = await companies.GetRoleAsync(companyId, userId, ct)
            ?? company.Members.Single(member => member.UserId == userId).Role;
        if (role != CompanyRole.Owner && (ownerOnly || role != CompanyRole.Administrator))
            throw new UnauthorizedAccessException(ownerOnly ? "Only the company owner can do this." : "Company administrator access is required.");
        return company;
    }

    private static string HashCode(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private async Task EnsureMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await companies.IsMemberAsync(companyId, userId, ct))
            throw new UnauthorizedAccessException("You are not a member of this company.");
    }

    private async Task EnsurePlatformAdministratorAsync(Guid requesterId, CancellationToken ct)
    {
        if (!await companies.IsPlatformAdministratorAsync(requesterId, ct))
            throw new UnauthorizedAccessException("Platform administrator access is required.");
    }

    private void EnsureRemovalConfigured()
    {
        if (events is null || departments is null || outbox is null || uow is null || accessRevoker is null)
            throw new InvalidOperationException("Company member removal dependencies are not configured.");
    }

    private async Task EnsureCanRemoveRoleAsync(Guid companyId, Guid userId, Guid requesterId, CancellationToken ct)
    {
        var targetRole = await companies.GetRoleAsync(companyId, userId, ct)
            ?? throw new KeyNotFoundException("Company member not found.");
        var requesterRole = await companies.GetRoleAsync(companyId, requesterId, ct)
            ?? throw new UnauthorizedAccessException("An active company membership is required.");
        if (targetRole == CompanyRole.Owner)
            throw new DomainConflictException("Transfer ownership before removing the company owner.");
        if (targetRole == CompanyRole.Administrator && requesterRole != CompanyRole.Owner)
            throw new UnauthorizedAccessException("Only the company owner can remove another administrator.");
    }

    private static CompanyDto ToDto(Company company) =>
        new(company.Id, company.Name, company.Members.Count);
}
