using ESEvents.Application.Abstractions;
using ESEvents.Application.Companies;
using ESEvents.Application.Departments;
using ESEvents.Application.Users;
using ESEvents.Domain.Companies;
using ESEvents.Domain.Common;
using ESEvents.Domain.Departments;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class DepartmentCompanyAccessTests
{
    private readonly Mock<IDepartmentRepository> departments = new();
    private readonly Mock<IUserRepository> users = new();
    private readonly Mock<ICompanyRepository> companies = new();
    private readonly Mock<IUnitOfWork> uow = new();
    private readonly Guid requester = Guid.NewGuid();
    private readonly Company company = Company.Create("Alpha");

    private DepartmentService Service() => new(departments.Object, users.Object, companies.Object, uow.Object);

    private void SetRole(CompanyRole role)
    {
        company.AddMember(requester, role);
        companies.Setup(c => c.IsActiveUserAsync(requester, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        companies.Setup(c => c.GetForUserAsync(requester, It.IsAny<CancellationToken>())).ReturnsAsync([company]);
        companies.Setup(c => c.IsMemberAsync(company.Id, requester, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        companies.Setup(c => c.GetRoleAsync(company.Id, requester, It.IsAny<CancellationToken>())).ReturnsAsync(role);
        companies.Setup(c => c.LockMembersForShareAsync(company.Id,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, IReadOnlyCollection<Guid> ids, CancellationToken _) =>
                Task.FromResult<IReadOnlyList<Guid>>(ids.ToArray()));
        uow.Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task>, CancellationToken>(async (action, ct) => await action(ct));
    }

    [Fact]
    public async Task GetForCompany_RejectsNonMemberBeforeLoadingDepartments()
    {
        var departments = new Mock<IDepartmentRepository>();
        var companies = new Mock<ICompanyRepository>();
        var service = new DepartmentService(departments.Object, Mock.Of<IUserRepository>(),
            companies.Object, Mock.Of<IUnitOfWork>());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.GetForCompanyAsync(Guid.NewGuid(), Guid.NewGuid()));
        departments.Verify(d => d.GetForCompanyAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_UsesManagersCompany()
    {
        SetRole(CompanyRole.Administrator);
        await Service().CreateAsync(requester, new CreateDepartmentRequest("Operations", null));
        departments.Verify(d => d.AddAsync(It.Is<Department>(value => value.CompanyId == company.Id), It.IsAny<CancellationToken>()), Times.Once);
        departments.Verify(d => d.NameExistsAsync(company.Id, "OPERATIONS", It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_RejectsOrdinaryMember()
    {
        SetRole(CompanyRole.Member);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Service().CreateAsync(requester, new CreateDepartmentRequest("Operations", null)));
        departments.Verify(d => d.AddAsync(It.IsAny<Department>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ForeignDepartment_CannotBeReadOrChanged()
    {
        SetRole(CompanyRole.Owner);
        var foreign = Department.Create("Other", companyId: Guid.NewGuid());
        departments.Setup(d => d.GetByIdAsync(foreign.Id, It.IsAny<CancellationToken>())).ReturnsAsync(foreign);
        Assert.Null(await Service().GetAsync(foreign.Id, requester));
        Assert.Null(await Service().UpdateAsync(foreign.Id, requester, new UpdateDepartmentRequest("Changed", null)));
        Assert.False(await Service().DeleteAsync(foreign.Id, requester));
        uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddMember_RejectsForeignUser()
    {
        SetRole(CompanyRole.Owner);
        var department = Department.Create("Own", companyId: company.Id);
        departments.Setup(d => d.GetByIdAsync(department.Id, It.IsAny<CancellationToken>())).ReturnsAsync(department);
        await Assert.ThrowsAsync<DomainException>(() =>
            Service().AddMemberAsync(department.Id, Guid.NewGuid(), requester));
        Assert.Empty(department.Members);
    }

    [Fact]
    public async Task GetForUser_ExcludesLegacyAndForeignDepartments()
    {
        SetRole(CompanyRole.Member);
        var own = Department.Create("Own", companyId: company.Id);
        var legacy = Department.Create("Legacy");
        var foreign = Department.Create("Foreign", companyId: Guid.NewGuid());
        departments.Setup(d => d.GetForUserAsync(requester, It.IsAny<CancellationToken>()))
            .ReturnsAsync([own, legacy, foreign]);
        var result = await Service().GetForUserAsync(requester, requester);
        Assert.Equal(own.Id, Assert.Single(result).Id);
    }
}
