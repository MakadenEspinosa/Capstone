using System.Text.Json;
using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using ESEvents.Application.Abstractions;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ChatReportServiceTests
{
    private readonly Company company = Company.Create("Test");
    private readonly Guid reporter = Guid.NewGuid();
    private readonly Guid reported = Guid.NewGuid();
    private readonly Guid reviewer = Guid.NewGuid();
    private readonly Mock<IChatReportRepository> reports = new();
    private readonly Mock<IChatRepository> messages = new();
    private readonly Mock<IChatConversationRepository> conversations = new();
    private readonly Mock<ICompanyRepository> companies = new();
    private readonly Mock<IGroupConversationRepository> groups = new();
    private readonly Mock<IGroupMessageRepository> groupMessages = new();
    private readonly Mock<IUnitOfWork> work = new();
    private readonly GroupConversation group;
    private readonly ChatReportService service;

    public ChatReportServiceTests()
    {
        company.AddMember(reporter);
        company.AddMember(reported, CompanyRole.Administrator);
        company.AddMember(reviewer, CompanyRole.Owner);
        foreach (var id in new[] { reporter, reported, reviewer })
        {
            companies.Setup(repo => repo.GetForUserAsync(id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { company });
            companies.Setup(repo => repo.IsMemberAsync(company.Id, id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
        }
        companies.Setup(repo => repo.GetRoleAsync(company.Id, reporter, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CompanyRole.Member);
        companies.Setup(repo => repo.GetRoleAsync(company.Id, reported, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CompanyRole.Administrator);
        companies.Setup(repo => repo.GetRoleAsync(company.Id, reviewer, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CompanyRole.Owner);
        companies.Setup(repo => repo.GetActiveMembersAsync(company.Id, Guid.Empty, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new CompanyMemberDto(reporter, "Reporter", "One"),
                new CompanyMemberDto(reported, "Reported", "Two")
            });
        var (user1, user2) = reporter < reported ? (reporter, reported) : (reported, reporter);
        conversations.Setup(repo => repo.GetAsync(company.Id, user1, user2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Conversation.Create(company.Id, user1, user2));
        group = GroupConversation.Create(company.Id, reporter, "Test group", [reported, reviewer]);
        groups.Setup(repo => repo.GetForUpdateAsync(company.Id, group.Id, It.IsAny<CancellationToken>())).ReturnsAsync(group);
        companies.Setup(repo => repo.LockMembersForShareAsync(company.Id,
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, IReadOnlyCollection<Guid> ids, CancellationToken _) => ids.ToArray());
        work.Setup(unit => unit.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> action, CancellationToken ct) => action(ct));
        service = new ChatReportService(reports.Object, messages.Object, conversations.Object, companies.Object,
            groups.Object, groupMessages.Object, work.Object);
    }

    [Fact]
    public async Task Submit_SavesOnlyServerVerifiedSelectedMessages()
    {
        var message = ChatMessage.Create(company.Id, reported, reporter, "selected text");
        messages.Setup(repo => repo.GetMessageAsync(company.Id, It.IsAny<Guid>(), It.IsAny<Guid>(),
                message.MessageTimestamp, message.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(message);
        ChatReport? saved = null;
        reports.Setup(repo => repo.AddAsync(It.IsAny<ChatReport>(), It.IsAny<CancellationToken>()))
            .Callback<ChatReport, CancellationToken>((report, _) => saved = report)
            .Returns(Task.CompletedTask);

        await service.SubmitAsync(company.Id, reporter, reported, "Explanation",
            [new(message.Id, message.MessageTimestamp)]);

        Assert.NotNull(saved);
        var excerpt = Assert.Single(JsonSerializer.Deserialize<List<ChatReportExcerpt>>(saved.ExcerptsJson)!);
        Assert.Equal(message.Content, excerpt.Content);
        Assert.Equal(message.SenderId, excerpt.SenderId);
    }

    [Fact]
    public async Task Submit_RejectsMissingOrDeletedMessageAndOutsider()
    {
        var message = ChatMessage.Create(company.Id, reported, reporter, "deleted");
        message.Delete();
        messages.Setup(repo => repo.GetMessageAsync(company.Id, It.IsAny<Guid>(), It.IsAny<Guid>(),
                message.MessageTimestamp, message.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(message);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            company.Id, reporter, reported, "Problem", [new(message.Id, message.MessageTimestamp)]));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitAsync(
            company.Id, reporter, reported, "Problem", [new(Guid.NewGuid(), 123)]));
        var outsider = Guid.NewGuid();
        companies.Setup(repo => repo.GetForUserAsync(outsider, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Company>());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SubmitAsync(
            company.Id, outsider, reported, "Problem", [new(message.Id, message.MessageTimestamp)]));
        reports.Verify(repo => repo.AddAsync(It.IsAny<ChatReport>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Review_RequiresAdminAndPassesReviewerToRepositoryForExclusion()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetForReviewerAsync(company.Id, reporter));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ResolveAsync(company.Id, reporter, Guid.NewGuid()));
        reports.Setup(repo => repo.GetForReviewerAsync(company.Id, reported, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ChatReport>());
        var result = await service.GetForReviewerAsync(company.Id, reported);
        Assert.Empty(result);
        reports.Verify(repo => repo.GetForReviewerAsync(company.Id, reported, It.IsAny<CancellationToken>()), Times.Once);
        var id = Guid.NewGuid();
        reports.Setup(repo => repo.DeleteForReviewerAsync(company.Id, reported, id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.ResolveAsync(company.Id, reported, id));
    }

    [Fact]
    public async Task Review_DoesNotReturnReportsAboutReviewerOrAnotherCompany()
    {
        var ownReport = ChatReport.Create(company.Id, reporter, reviewer, "Reporter", "Owner",
            "Own report", "[]", group.Id, group.Name);
        var foreignReport = ChatReport.Create(Guid.NewGuid(), reporter, reported, "Reporter", "Reported",
            "Foreign report", "[]");
        var visibleReport = ChatReport.Create(company.Id, reporter, reported, "Reporter", "Reported",
            "Visible report", "[]");
        reports.Setup(repo => repo.GetForReviewerAsync(company.Id, reviewer, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { ownReport, foreignReport, visibleReport });

        var result = await service.GetForReviewerAsync(company.Id, reviewer);

        Assert.Equal("Visible report", Assert.Single(result).Description);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.GetForReviewerAsync(Guid.NewGuid(), reviewer));
    }

    [Fact]
    public async Task GroupReportCopiesExactContextFromAnySenderWithSnapshotNames()
    {
        var message = new GroupMessageDto(Guid.NewGuid(), company.Id, group.Id, reviewer,
            "Third participant", "Context not authored by the reported user", 123, DateTimeOffset.UtcNow);
        groupMessages.Setup(repo => repo.GetMessageAsync(company.Id, group.Id, message.Timestamp, message.Id,
            It.IsAny<CancellationToken>())).ReturnsAsync(message);
        ChatReport? saved = null;
        reports.Setup(repo => repo.AddAsync(It.IsAny<ChatReport>(), It.IsAny<CancellationToken>()))
            .Callback<ChatReport, CancellationToken>((report, _) => saved = report).Returns(Task.CompletedTask);
        await service.SubmitGroupAsync(company.Id, group.Id, reporter, reported, "Explanation",
            [new(message.Id, message.Timestamp)]);
        Assert.NotNull(saved);
        Assert.Equal(group.Id, saved.GroupId);
        Assert.Equal(group.Name, saved.GroupName);
        var excerpt = Assert.Single(JsonSerializer.Deserialize<List<ChatReportExcerpt>>(saved.ExcerptsJson)!);
        Assert.Equal(message.Content, excerpt.Content);
        Assert.Equal("Third participant", excerpt.SenderName);
        Assert.Equal(reviewer, excerpt.SenderId);
    }

    [Fact]
    public async Task GroupReportRejectsUnavailableMessagesRemovedMembersAndForeignGroups()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitGroupAsync(company.Id, group.Id,
            reporter, reported, "Explanation", [new(Guid.NewGuid(), 123)]));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.SubmitGroupAsync(company.Id, Guid.NewGuid(),
            reporter, reported, "Explanation", [new(Guid.NewGuid(), 123)]));
        group.RemoveMember(reporter, reported);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SubmitGroupAsync(company.Id, group.Id,
            reporter, reported, "Explanation", [new(Guid.NewGuid(), 123)]));
        reports.Verify(repo => repo.AddAsync(It.IsAny<ChatReport>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GroupReportRejectsSelfDuplicatesAndMoreThanFiftyExcerpts()
    {
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitGroupAsync(company.Id, group.Id,
            reporter, reporter, "Explanation", [new(id, 123)]));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitGroupAsync(company.Id, group.Id,
            reporter, reported, "Explanation", [new(id, 123), new(id, 123)]));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SubmitGroupAsync(company.Id, group.Id,
            reporter, reported, "Explanation", Enumerable.Range(0, 51).Select(_ => new ReportMessageSelection(Guid.NewGuid(), 123)).ToArray()));
        reports.Verify(repo => repo.AddAsync(It.IsAny<ChatReport>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
