using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Application.Users;
using ESEvents.Domain.Companies;
using ESEvents.Domain.Common;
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
    public async Task CompanyMember_CannotBeSuspendedUntilRevocationExists()
    {
        SetRole(CompanyRole.Administrator);
        companies.Setup(c => c.GetForUserAsync(colleague, It.IsAny<CancellationToken>())).ReturnsAsync([company]);
        await Assert.ThrowsAsync<DomainConflictException>(() => Service().SuspendAsync(colleague, requester));
    }
}
