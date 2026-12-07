using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class GroupConversationServiceTests
{
    private readonly Company company = Company.Create("Team");
    private readonly Guid actor = Guid.NewGuid();
    private readonly Guid second = Guid.NewGuid();
    private readonly Guid third = Guid.NewGuid();
    private readonly Mock<IGroupConversationRepository> groups = new();
    private readonly Mock<ICompanyRepository> companies = new();
    private readonly Mock<IUnitOfWork> unitOfWork = new();
    private readonly GroupConversationService service;
    private readonly GroupConversation group;

    public GroupConversationServiceTests()
    {
        foreach (var user in new[] { actor, second, third }) AllowCompanyMember(user);
        companies.Setup(repo => repo.LockMembersForShareAsync(company.Id,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, IReadOnlyCollection<Guid> ids, CancellationToken _) => ids.ToArray());
        companies.Setup(repo => repo.GetActiveMembersAsync(company.Id, Guid.Empty, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { actor, second, third }.Select(id => new CompanyMemberDto(id, "Test", "User")).ToArray());
        unitOfWork.Setup(work => work.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> action, CancellationToken ct) => action(ct));
        group = GroupConversation.Create(company.Id, actor, "Group", [second, third]);
        groups.Setup(repo => repo.GetAsync(company.Id, group.Id, It.IsAny<CancellationToken>())).ReturnsAsync(group);
        groups.Setup(repo => repo.GetForUpdateAsync(company.Id, group.Id, It.IsAny<CancellationToken>())).ReturnsAsync(group);
        service = new GroupConversationService(groups.Object, companies.Object, unitOfWork.Object);
    }

    private void AllowCompanyMember(Guid user)
    {
        companies.Setup(repo => repo.GetForUserAsync(user, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { company });
        companies.Setup(repo => repo.IsMemberAsync(company.Id, user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
    }

    [Fact]
    public async Task CreatePersistsOnlyAfterValidatingCompanyMembers()
    {
        var created = await service.CreateAsync(company.Id, actor, "New group", [second, third]);
        Assert.Equal(3, created.Members.Count);
        groups.Verify(repo => repo.AddAsync(It.IsAny<GroupConversation>(), It.IsAny<CancellationToken>()), Times.Once);
        unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);

        var outsider = Guid.NewGuid();
        companies.Setup(repo => repo.GetForUserAsync(outsider, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Company>());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.CreateAsync(company.Id, actor, "Denied", [second, outsider]));
        groups.Verify(repo => repo.AddAsync(It.IsAny<GroupConversation>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CompanyMemberOutsideGroupCannotReadOrChangeIt()
    {
        var outsider = Guid.NewGuid();
        AllowCompanyMember(outsider);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAsync(company.Id, outsider, group.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RenameAsync(company.Id, outsider, group.Id, "Denied"));
        unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RemovalRevokesAccessAndReaddingRestoresMembership()
    {
        await service.RemoveMemberAsync(company.Id, second, group.Id, actor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetAsync(company.Id, actor, group.Id));
        await service.AddMemberAsync(company.Id, second, group.Id, actor);
        Assert.Equal(3, (await service.GetAsync(company.Id, actor, group.Id)).Members.Count);
        groups.Verify(repo => repo.GetForUpdateAsync(company.Id, group.Id, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task PersonalSettingsDoNotAffectAnotherMember()
    {
        await service.SetMutedAsync(company.Id, actor, group.Id, true);
        await service.SetArchivedAsync(company.Id, actor, group.Id, true);
        var own = await service.GetAsync(company.Id, actor, group.Id);
        var other = await service.GetAsync(company.Id, second, group.Id);
        Assert.True(own.IsMuted);
        Assert.True(own.IsArchived);
        Assert.False(other.IsMuted);
        Assert.False(other.IsArchived);
    }

    [Fact]
    public async Task AddEnforcesLimitUnderLockedGroup()
    {
        var fourth = Guid.NewGuid();
        var fifth = Guid.NewGuid();
        var sixth = Guid.NewGuid();
        foreach (var user in new[] { fourth, fifth, sixth }) AllowCompanyMember(user);
        await service.AddMemberAsync(company.Id, actor, group.Id, fourth);
        await service.AddMemberAsync(company.Id, actor, group.Id, fifth);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddMemberAsync(company.Id, actor, group.Id, sixth));
        Assert.Equal(5, group.Members.Count);
        unitOfWork.Verify(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
