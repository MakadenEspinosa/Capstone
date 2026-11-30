using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Application.Departments;
using ESEvents.Application.Events;
using ESEvents.Application.Users;
using ESEvents.Domain.Common;
using ESEvents.Domain.Companies;
using ESEvents.Domain.Departments;
using ESEvents.Domain.Events;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class EventCompanyIsolationTests
{
    private readonly Mock<IEventRepository> events = new();
    private readonly Mock<IUserRepository> users = new();
    private readonly Mock<IDepartmentRepository> departments = new();
    private readonly Mock<ICompanyRepository> companies = new();
    private readonly Mock<IEventNotifier> notifier = new();
    private readonly Mock<IUnitOfWork> unitOfWork = new();
    private readonly Guid userId = Guid.NewGuid();
    private readonly Company company = Company.Create("Alpha");
    private readonly DateTimeOffset start = DateTimeOffset.Parse("2026-11-21T12:00:00Z");

    public EventCompanyIsolationTests()
    {
        company.AddMember(userId, CompanyRole.Member);
        companies.Setup(c => c.IsActiveUserAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        companies.Setup(c => c.GetForUserAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync([company]);
        companies.Setup(c => c.IsMemberAsync(company.Id, userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        companies.Setup(c => c.GetRoleAsync(company.Id, userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CompanyRole.Member);
        companies.Setup(c => c.LockMembersForShareAsync(company.Id,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                Task.FromResult<IReadOnlyList<Guid>>(ids.Where(id => id == userId).ToArray()));
        unitOfWork.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task>, CancellationToken>(async (action, ct) => await action(ct));
    }

    private EventService Service() =>
        new(events.Object, users.Object, departments.Object, companies.Object, notifier.Object, unitOfWork.Object);

    [Fact]
    public async Task Get_RejectsOtherCompanyEvenForPlatformAdministratorAndParticipant()
    {
        var foreign = Event.Create("Other", start, start.AddHours(1), false, userId, companyId: Guid.NewGuid());
        events.Setup(e => e.GetByIdAsync(foreign.Id, It.IsAny<CancellationToken>())).ReturnsAsync(foreign);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().GetAsync(foreign.Id, userId, true));
    }

    [Fact]
    public async Task Get_RejectsUnassignedLegacyEvent()
    {
        var legacy = Event.Create("Legacy", start, start.AddHours(1), false, userId);
        events.Setup(e => e.GetByIdAsync(legacy.Id, It.IsAny<CancellationToken>())).ReturnsAsync(legacy);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().GetAsync(legacy.Id, userId, true));
    }

    [Fact]
    public async Task Calendar_UsesCompanyRoleNotGlobalAdministratorFlag()
    {
        events.Setup(e => e.GetVisibleInRangeAsync(company.Id, userId, false, start, start.AddDays(1), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        await Service().GetCalendarEventsAsync(userId, true, start, start.AddDays(1));
        events.VerifyAll();
    }

    [Fact]
    public async Task Calendar_RejectsUserWithoutCompany()
    {
        companies.Setup(c => c.GetForUserAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Service().GetCalendarEventsAsync(userId, true, start, start.AddDays(1)));
        events.Verify(e => e.GetVisibleInRangeAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Calendar_RejectsInactiveUser()
    {
        companies.Setup(c => c.IsActiveUserAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync(false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Service().GetCalendarEventsAsync(userId, true, start, start.AddDays(1)));
        events.Verify(e => e.GetVisibleInRangeAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Calendar_UsesCompanyAdministratorRole()
    {
        var administrator = Company.Create("Admin company");
        administrator.AddMember(userId, CompanyRole.Administrator);
        companies.Setup(c => c.GetForUserAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync([administrator]);
        events.Setup(e => e.GetVisibleInRangeAsync(administrator.Id, userId, true, start, start.AddDays(1), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        await Service().GetCalendarEventsAsync(userId, false, start, start.AddDays(1));
        events.VerifyAll();
    }

    [Fact]
    public async Task Get_RejectsForeignDepartmentMembership()
    {
        var foreignDepartment = Department.Create("Other", companyId: Guid.NewGuid());
        var ownEvent = Event.Create("Own", start, start.AddHours(1), false, Guid.NewGuid(), foreignDepartment.Id, companyId: company.Id);
        events.Setup(e => e.GetByIdAsync(ownEvent.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ownEvent);
        departments.Setup(d => d.GetByIdAsync(foreignDepartment.Id, It.IsAny<CancellationToken>())).ReturnsAsync(foreignDepartment);
        departments.Setup(d => d.IsMemberAsync(foreignDepartment.Id, userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().GetAsync(ownEvent.Id, userId, false));
    }

    [Fact]
    public async Task Get_DoesNotExposeForeignParticipant()
    {
        var foreignUser = Guid.NewGuid();
        var ownEvent = Event.Create("Own", start, start.AddHours(1), false, userId, companyId: company.Id);
        ownEvent.AddParticipant(foreignUser);
        events.Setup(e => e.GetByIdAsync(ownEvent.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ownEvent);
        var result = await Service().GetAsync(ownEvent.Id, userId, false);
        Assert.Equal(userId, Assert.Single(result!.Participants).UserId);
    }

    [Fact]
    public async Task Update_RejectsForeignNotificationRecipientBeforeMutating()
    {
        var ownEvent = Event.Create("Own", start, start.AddHours(1), false, userId, companyId: company.Id);
        ownEvent.AddParticipant(Guid.NewGuid());
        events.Setup(e => e.GetByIdAsync(ownEvent.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ownEvent);
        await Assert.ThrowsAsync<DomainConflictException>(() => Service().UpdateAsync(ownEvent.Id, userId, false,
            new UpdateEventRequest("Changed", start, start.AddHours(1), false, null, null)));
        Assert.Equal("Own", ownEvent.Title);
        notifier.Verify(n => n.NotifyUpdatedAsync(It.IsAny<Event>(), It.IsAny<EventSnapshot>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddParticipant_RejectsOtherCompanyBeforeNotification()
    {
        var ownEvent = Event.Create("Own", start, start.AddHours(1), false, userId, companyId: company.Id);
        var foreignUser = Guid.NewGuid();
        events.Setup(e => e.GetByIdAsync(ownEvent.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ownEvent);
        var activeUser = ESEvents.Domain.Users.User.Register(
            ESEvents.Domain.Users.Email.Create("other@example.test"), "hash",
            ESEvents.Domain.Users.UserProfile.Create("Other", "User"));
        users.Setup(u => u.GetByIdAsync(foreignUser, It.IsAny<CancellationToken>())).ReturnsAsync(activeUser);
        await Assert.ThrowsAnyAsync<DomainException>(() =>
            Service().AddParticipantAsync(ownEvent.Id, userId, false, foreignUser, EventRole.Member));
        notifier.Verify(n => n.NotifyInvitedAsync(It.IsAny<Event>(), It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Single(ownEvent.Participants);
    }

    [Fact]
    public async Task Update_RejectsOtherCompanyDepartment()
    {
        var ownEvent = Event.Create("Own", start, start.AddHours(1), false, userId, companyId: company.Id);
        var foreignDepartment = Department.Create("Other", companyId: Guid.NewGuid());
        events.Setup(e => e.GetByIdAsync(ownEvent.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ownEvent);
        departments.Setup(d => d.GetByIdAsync(foreignDepartment.Id, It.IsAny<CancellationToken>())).ReturnsAsync(foreignDepartment);
        await Assert.ThrowsAsync<DomainException>(() => Service().UpdateAsync(ownEvent.Id, userId, false,
            new UpdateEventRequest("Changed", start, start.AddHours(1), false, foreignDepartment.Id, null)));
        Assert.Equal("Own", ownEvent.Title);
    }

    [Fact]
    public async Task Create_StoresCreatorCompany()
    {
        var creator = ESEvents.Domain.Users.User.Register(
            ESEvents.Domain.Users.Email.Create("creator@example.test"), "hash",
            ESEvents.Domain.Users.UserProfile.Create("Test", "Creator"));
        users.Setup(u => u.GetByIdAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync(creator);
        users.Setup(u => u.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        await Service().CreateAsync(userId, false, new CreateEventRequest("Own", start, start.AddHours(1), false, null, null));
        events.Verify(e => e.AddAsync(It.Is<Event>(value => value.CompanyId == company.Id), It.IsAny<CancellationToken>()), Times.Once);
    }
}
