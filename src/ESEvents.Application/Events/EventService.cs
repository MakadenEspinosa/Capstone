using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Application.Departments;
using ESEvents.Application.Users;
using ESEvents.Domain.Common;
using ESEvents.Domain.Departments;
using ESEvents.Domain.Events;
using ESEvents.Domain.Companies;

namespace ESEvents.Application.Events;

public sealed class EventService(
    IEventRepository events,
    IUserRepository users,
    IDepartmentRepository departments,
    ICompanyRepository companies,
    IEventNotifier notifier,
    IUnitOfWork uow) : IEventService
{
    public async Task<IReadOnlyList<CalendarEventDto>> GetCalendarEventsAsync(
        Guid userId,
        bool isAdministrator,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        CancellationToken ct = default)
    {
        if (rangeEnd <= rangeStart)
            throw new DomainException("Calendar range end must be after its start.");

        var (companyId, isCompanyAdmin) = await GetCompanyAccessAsync(userId, ct);
        var result = await events.GetVisibleInRangeAsync(
            companyId, userId, isCompanyAdmin, rangeStart.ToUniversalTime(), rangeEnd.ToUniversalTime(), ct);
        var visible = new List<CalendarEventDto>(result.Count);
        foreach (var item in result)
            visible.Add(await ToDtoAsync(item, userId, isCompanyAdmin, ct));
        return visible;
    }

    public async Task<CalendarEventDto?> GetAsync(Guid id, Guid userId, bool isAdministrator, CancellationToken ct = default)
    {
        var @event = await events.GetByIdAsync(id, ct);
        if (@event is null) return null;
        var (companyId, isCompanyAdmin) = await GetCompanyAccessAsync(userId, ct);
        EnsureCompany(@event, companyId);
        await EnsureCanViewAsync(@event, userId, isCompanyAdmin, ct);
        return await ToDtoAsync(@event, userId, isCompanyAdmin, ct);
    }

    public async Task<CalendarEventDto> CreateAsync(
        Guid creatorUserId,
        bool isAdministrator,
        CreateEventRequest request,
        CancellationToken ct = default)
    {
        CalendarEventDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            await EnsureActiveUserAsync(creatorUserId, token);
            var (companyId, _) = await GetCompanyAccessAsync(creatorUserId, token);
            var participantIds = request.ParticipantUserIds ?? [];
            var requiredMembers = participantIds.Append(creatorUserId).Distinct().ToArray();
            var isCompanyAdmin = await LockCompanyUsersAsync(companyId, creatorUserId, requiredMembers, token);
            await EnsureDepartmentAsync(request.DepartmentId, companyId, token);
            if (request.DepartmentId is { } departmentId && !isCompanyAdmin &&
                !await departments.IsMemberAsync(departmentId, creatorUserId, token))
                throw new UnauthorizedAccessException("You must belong to the department to schedule an event for it.");
            var @event = Event.Create(
                request.Title, request.Start, request.End, request.AllDay, creatorUserId,
                request.DepartmentId, request.Description, companyId);

            var activeUsers = await users.GetByIdsAsync(participantIds, token);
            if (activeUsers.Count != participantIds.Distinct().Count() || activeUsers.Any(user => !user.IsActive))
                throw new DomainException("One or more selected users do not exist or are inactive.");
            foreach (var participantId in participantIds)
                await EnsureCompanyMemberAsync(companyId, participantId, token);

            foreach (var participantId in participantIds.Where(id => id != creatorUserId))
                @event.AddParticipant(participantId);

            await notifier.NotifyInvitedAsync(@event, creatorUserId, @event.Participants.Select(p => p.UserId).ToArray(), token);
            await events.AddAsync(@event, token);
            await uow.SaveChangesAsync(token);
            result = await ToDtoAsync(@event, creatorUserId, isCompanyAdmin, token);
        }, ct);
        return result!;
    }

    public async Task<CalendarEventDto?> UpdateAsync(
        Guid id,
        Guid userId,
        bool isAdministrator,
        UpdateEventRequest request,
        CancellationToken ct = default)
    {
        CalendarEventDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var @event = await events.GetByIdAsync(id, token);
            if (@event is null) return;
            var (companyId, _) = await GetCompanyAccessAsync(userId, token);
            EnsureCompany(@event, companyId);
            var isCompanyAdmin = await LockCompanyUsersAsync(
                companyId, userId, @event.Participants.Select(p => p.UserId).Append(userId), token);
            EnsureCompany(@event, companyId);
            EnsureCanManage(@event, userId, isCompanyAdmin);
            await EnsureSafeRecipientsAsync(@event, companyId, token);
            await EnsureDepartmentAsync(request.DepartmentId, companyId, token);
            if (request.DepartmentId is { } departmentId && !isCompanyAdmin &&
                !await departments.IsMemberAsync(departmentId, userId, token))
                throw new UnauthorizedAccessException("You must belong to the department to tag an event with it.");

            var before = EventSnapshot.From(@event);
            @event.UpdateDetails(request.Title, request.Start, request.End, request.AllDay, request.DepartmentId, request.Description);
            await notifier.NotifyUpdatedAsync(@event, before, userId, token);
            await uow.SaveChangesAsync(token);
            result = await ToDtoAsync(@event, userId, isCompanyAdmin, token);
        }, ct);
        return result;
    }

    public async Task<bool> DeleteAsync(Guid id, Guid userId, bool isAdministrator, CancellationToken ct = default)
    {
        var deleted = false;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var @event = await events.GetByIdAsync(id, token);
            if (@event is null) return;
            var (companyId, _) = await GetCompanyAccessAsync(userId, token);
            EnsureCompany(@event, companyId);
            var isCompanyAdmin = await LockCompanyUsersAsync(
                companyId, userId, @event.Participants.Select(p => p.UserId).Append(userId), token);
            EnsureCompany(@event, companyId);
            EnsureCanManage(@event, userId, isCompanyAdmin);
            await EnsureSafeRecipientsAsync(@event, companyId, token);
            await notifier.NotifyCancelledAsync(@event, userId, token);
            await events.RemoveAsync(@event, token);
            await uow.SaveChangesAsync(token);
            deleted = true;
        }, ct);
        return deleted;
    }

    public async Task<CalendarEventDto?> AddParticipantAsync(
        Guid id,
        Guid userId,
        bool isAdministrator,
        Guid participantUserId,
        EventRole role,
        CancellationToken ct = default)
    {
        CalendarEventDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var @event = await events.GetByIdAsync(id, token);
            if (@event is null) return;
            var (companyId, _) = await GetCompanyAccessAsync(userId, token);
            EnsureCompany(@event, companyId);
            var isCompanyAdmin = await LockCompanyUsersAsync(companyId, userId,
                @event.Participants.Select(p => p.UserId).Append(userId).Append(participantUserId), token);
            EnsureCompany(@event, companyId);
            EnsureCanManage(@event, userId, isCompanyAdmin);
            EnsureValidRole(role);
            await EnsureActiveUserAsync(participantUserId, token);
            await EnsureCompanyMemberAsync(companyId, participantUserId, token);
            await EnsureSafeRecipientsAsync(@event, companyId, token);
            @event.AddParticipant(participantUserId, role);
            await notifier.NotifyInvitedAsync(@event, userId, [participantUserId], token);
            await uow.SaveChangesAsync(token);
            result = await ToDtoAsync(@event, userId, isCompanyAdmin, token);
        }, ct);
        return result;
    }

    public async Task<CalendarEventDto?> ChangeParticipantRoleAsync(
        Guid id,
        Guid userId,
        bool isAdministrator,
        Guid participantUserId,
        EventRole role,
        CancellationToken ct = default)
    {
        CalendarEventDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var @event = await events.GetByIdAsync(id, token);
            if (@event is null) return;
            var (companyId, _) = await GetCompanyAccessAsync(userId, token);
            EnsureCompany(@event, companyId);
            var isCompanyAdmin = await LockCompanyUsersAsync(
                companyId, userId, @event.Participants.Select(p => p.UserId).Append(userId), token);
            EnsureCompany(@event, companyId);
            EnsureCanManage(@event, userId, isCompanyAdmin);
            EnsureValidRole(role);
            await EnsureSafeRecipientsAsync(@event, companyId, token);
            @event.ChangeParticipantRole(participantUserId, role);
            await uow.SaveChangesAsync(token);
            result = await ToDtoAsync(@event, userId, isCompanyAdmin, token);
        }, ct);
        return result;
    }

    public async Task<CalendarEventDto?> RemoveParticipantAsync(
        Guid id,
        Guid userId,
        bool isAdministrator,
        Guid participantUserId,
        CancellationToken ct = default)
    {
        CalendarEventDto? result = null;
        await uow.ExecuteInTransactionAsync(async token =>
        {
            var @event = await events.GetByIdAsync(id, token);
            if (@event is null) return;
            var (companyId, _) = await GetCompanyAccessAsync(userId, token);
            EnsureCompany(@event, companyId);
            var isCompanyAdmin = await LockCompanyUsersAsync(
                companyId, userId, @event.Participants.Select(p => p.UserId).Append(userId), token);
            EnsureCompany(@event, companyId);
            EnsureCanManage(@event, userId, isCompanyAdmin);
            await EnsureSafeRecipientsAsync(@event, companyId, token);
            @event.RemoveParticipant(participantUserId);
            await uow.SaveChangesAsync(token);
            result = await ToDtoAsync(@event, userId, isCompanyAdmin, token);
        }, ct);
        return result;
    }

    private async Task<bool> LockCompanyUsersAsync(
        Guid companyId, Guid requesterId, IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var required = userIds.Distinct().Order().ToArray();
        var locked = await companies.LockMembersForShareAsync(companyId, required, ct);
        if (locked.Count != required.Length)
            throw new DomainConflictException("All event participants must remain active company members while the event is changed.");
        foreach (var userId in required)
            await EnsureCompanyMemberAsync(companyId, userId, ct);
        var role = await companies.GetRoleAsync(companyId, requesterId, ct)
            ?? throw new UnauthorizedAccessException("An active company membership is required.");
        return role is CompanyRole.Owner or CompanyRole.Administrator;
    }

    private async Task EnsureActiveUserAsync(Guid userId, CancellationToken ct)
    {
        var user = await users.GetByIdAsync(userId, ct);
        if (user is null || !user.IsActive)
            throw new DomainException("User does not exist or is inactive.");
    }

    private async Task EnsureDepartmentAsync(Guid? departmentId, Guid companyId, CancellationToken ct)
    {
        if (departmentId is null) return;
        var department = await departments.GetByIdAsync(departmentId.Value, ct);
        if (department is null || department.CompanyId != companyId)
            throw new DomainException("Department not found in your company.");
    }

    private async Task<(Guid CompanyId, bool IsAdmin)> GetCompanyAccessAsync(Guid userId, CancellationToken ct)
    {
        if (!await companies.IsActiveUserAsync(userId, ct))
            throw new UnauthorizedAccessException("An active company membership is required.");
        var memberships = await companies.GetForUserAsync(userId, ct);
        if (memberships.Count != 1)
            throw new UnauthorizedAccessException("An active company membership is required.");
        var company = memberships[0];
        var role = company.Members.Single(member => member.UserId == userId).Role;
        return (company.Id, role is CompanyRole.Owner or CompanyRole.Administrator);
    }

    private async Task EnsureCompanyMemberAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await companies.IsMemberAsync(companyId, userId, ct))
            throw new DomainException("Participants must be active members of your company.");
    }

    private async Task EnsureSafeRecipientsAsync(Event @event, Guid companyId, CancellationToken ct)
    {
        foreach (var participant in @event.Participants)
            if (!await companies.IsMemberAsync(companyId, participant.UserId, ct))
                throw new DomainConflictException("This event contains a participant who is not an active company member. Remove them before sending notifications.");
    }

    private async Task<CalendarEventDto> ToDtoAsync(Event @event, Guid userId, bool isAdministrator, CancellationToken ct)
    {
        var dto = CalendarEventDto.From(@event, userId, isAdministrator);
        var participants = new List<EventParticipantDto>();
        foreach (var participant in dto.Participants)
            if (await companies.IsMemberAsync(@event.CompanyId!.Value, participant.UserId, ct))
                participants.Add(participant);
        var department = @event.DepartmentId is { } departmentId && @event.CompanyId is { } companyId
            ? await departments.GetCalendarInfoAsync(departmentId, companyId, ct)
            : null;
        return dto with
        {
            Participants = participants,
            DepartmentName = department?.Name,
            DepartmentColor = department?.Color
        };
    }

    private static void EnsureCompany(Event @event, Guid companyId)
    {
        if (@event.CompanyId != companyId)
            throw new UnauthorizedAccessException("You do not have access to this event.");
    }
    private async Task EnsureCanViewAsync(Event @event, Guid userId, bool isAdministrator, CancellationToken ct)
    {
        if (isAdministrator || @event.Participants.Any(p => p.UserId == userId)) return;
        if (@event.DepartmentId is { } departmentId)
        {
            var department = await departments.GetByIdAsync(departmentId, ct);
            if (department?.CompanyId == @event.CompanyId &&
                await departments.IsMemberAsync(departmentId, userId, ct)) return;
        }
        throw new UnauthorizedAccessException("You do not have access to this event.");
    }

    private static void EnsureCanManage(Event @event, Guid userId, bool isAdministrator)
    {
        if (isAdministrator || @event.Participants.Any(p => p.UserId == userId && p.Role == EventRole.Organizer)) return;
        throw new UnauthorizedAccessException("Only event organizers or administrators can make this change.");
    }

    private static void EnsureValidRole(EventRole role)
    {
        if (!Enum.IsDefined(role))
            throw new DomainException("Event role is invalid.");
    }
}
