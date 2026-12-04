using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Application.Users;
using ESEvents.Domain.Companies;
using ESEvents.Domain.Common;
using ESEvents.Domain.Users;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class UserCompanyAccessTests
{
    private readonly Mock<IUserRepository> users = new();
    private readonly Mock<ICompanyRepository> companies = new();
    private readonly Guid requester = Guid.NewGuid();
    private readonly Guid colleague = Guid.NewGuid();
    private readonly Company company = Company.Create("Alpha");

    private UserService Service() => new(users.Object, Mock.Of<IPasswordHasher>(), Mock.Of<IUnitOfWork>(), companies.Object);

    private void SetRole(CompanyRole role)
    {
        company.AddMember(requester, role);
        company.AddMember(colleague);
        companies.Setup(c => c.IsActiveUserAsync(requester, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        companies.Setup(c => c.GetForUserAsync(requester, It.IsAny<CancellationToken>())).ReturnsAsync([company]);
    }

    [Fact]
    public async Task Directory_OnlyQueriesOwnCompanyIds()
    {
        SetRole(CompanyRole.Administrator);
        users.Setup(u => u.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        await Service().GetForCompanyAsync(requester);
        users.Verify(u => u.GetByIdsAsync(It.Is<IReadOnlyCollection<Guid>>(ids =>
            ids.Count == 2 && ids.Contains(requester) && ids.Contains(colleague)), It.IsAny<CancellationToken>()), Times.Once);
        users.Verify(u => u.GetAllAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Member_CannotReadDetailedDirectory()
    {
        SetRole(CompanyRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().GetForCompanyAsync(requester));
        users.Verify(u => u.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Member_CanReadLimitedDirectoryForOwnCompany()
    {
        SetRole(CompanyRole.Member);
        company.ChangeRole(colleague, CompanyRole.Administrator);
        var suspendedUser = Guid.NewGuid();
        company.AddMember(suspendedUser);
        users.Setup(u => u.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                CreateUser(requester, "member@example.com", "Company", "Member", phoneNumber: "+1 555 0100"),
                CreateUser(colleague, "admin@example.com", "Company", "Admin"),
                CreateUser(suspendedUser, "suspended@example.com", "Inactive", "Member", UserStatus.Suspended)
            ]);

        var directory = await Service().GetCompanyDirectoryAsync(requester);

        Assert.Equal(2, directory.Count);
        var currentMember = directory.Single(user => user.Id == requester);
        Assert.Equal("member@example.com", currentMember.Email);
        Assert.Equal("+1 555 0100", currentMember.PhoneNumber);
        Assert.Equal("Member", currentMember.Role);
        Assert.Equal("Admin", directory.Single(user => user.Id == colleague).Role);
        users.Verify(u => u.GetByIdsAsync(It.Is<IReadOnlyCollection<Guid>>(ids =>
            ids.Count == 3 && ids.Contains(requester) && ids.Contains(colleague) && ids.Contains(suspendedUser)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Administrator_CannotModifyForeignUser()
    {
        SetRole(CompanyRole.Administrator);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Service().UpdateAsync(Guid.NewGuid(), requester, new UpdateUserRequest("A", "B", null, null)));
        users.Verify(u => u.UpdateAsync(It.IsAny<ESEvents.Domain.Users.User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Member_CannotModifyColleague()
    {
        SetRole(CompanyRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().DeleteAsync(colleague, requester));
    }

    [Fact]
    public async Task ProfileImageKey_CannotBeReadAcrossCompanyBoundary()
    {
        SetRole(CompanyRole.Member);
        var foreignUser = Guid.NewGuid();
        companies.Setup(c => c.IsMemberAsync(company.Id, foreignUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Service().GetProfileImageKeyAsync(foreignUser, requester));

        users.Verify(u => u.GetByIdAsync(foreignUser, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CompanyMember_CannotBeSuspendedUntilRevocationExists()
    {
        SetRole(CompanyRole.Administrator);
        companies.Setup(c => c.GetForUserAsync(colleague, It.IsAny<CancellationToken>())).ReturnsAsync([company]);
        await Assert.ThrowsAsync<DomainConflictException>(() => Service().SuspendAsync(colleague, requester));
    }

    private static User CreateUser(
        Guid id, string email, string firstName, string lastName,
        UserStatus status = UserStatus.Active, string? phoneNumber = null) =>
        User.Rehydrate(
            id,
            Email.Create(email),
            "hashed-password",
            UserProfile.Create(firstName, lastName, phoneNumber),
            SystemRole.User,
            status,
            DateTime.UtcNow,
            null);
}
