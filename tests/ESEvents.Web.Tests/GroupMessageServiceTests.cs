using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using ESEvents.Web.Hubs;
using ESEvents.Web.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class GroupMessageServiceTests
{
    private readonly Guid sender = Guid.NewGuid();
    private readonly Guid receiver = Guid.NewGuid();
    private readonly Guid third = Guid.NewGuid();
    private readonly Company company = Company.Create("Team");
    private readonly GroupConversation group;
    private readonly Mock<IGroupConversationRepository> groups = new();
    private readonly Mock<IGroupMessageRepository> messages = new();
    private readonly Mock<ICompanyRepository> companies = new();
    private readonly Mock<IUnitOfWork> work = new();
    private readonly Mock<IGroupMessageNotifier> notifier = new();
    private readonly Mock<IGroupMessageDispatchRepository> dispatches = new();
    private readonly Dictionary<Guid, GroupMessageDispatch> queued = [];
    private readonly GroupMessageService service;
    private readonly GroupMessageDispatcher dispatcher;
    private readonly Mock<IChatAttachmentRepository> attachments = new();

    public GroupMessageServiceTests()
    {
        foreach (var user in new[] { sender, receiver, third })
        {
            companies.Setup(repo => repo.GetForUserAsync(user, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { company });
            companies.Setup(repo => repo.IsMemberAsync(company.Id, user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        }
        companies.Setup(repo => repo.LockMembersForShareAsync(It.IsAny<Guid>(),
            It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<Guid>());
        companies.Setup(repo => repo.LockMembersForShareAsync(company.Id,
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, IReadOnlyCollection<Guid> ids, CancellationToken _) => ids.ToArray());
        companies.Setup(repo => repo.GetActiveMembersAsync(company.Id, Guid.Empty, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { sender, receiver, third }.Select(id => new CompanyMemberDto(id, "Test", "User")).ToArray());
        group = GroupConversation.Create(company.Id, sender, "Group", [receiver, third]);
        groups.Setup(repo => repo.GetForUpdateAsync(company.Id, group.Id, It.IsAny<CancellationToken>())).ReturnsAsync(group);
        work.Setup(unit => unit.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> action, CancellationToken ct) => action(ct));
        dispatches.Setup(repo => repo.AddAsync(It.IsAny<GroupMessageDispatch>(), It.IsAny<CancellationToken>()))
            .Callback((GroupMessageDispatch item, CancellationToken _) => queued.Add(item.Id, item)).Returns(Task.CompletedTask);
        dispatches.Setup(repo => repo.GetAsync(company.Id, group.Id, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid _, Guid id, CancellationToken _) => queued.GetValueOrDefault(id));
        dispatches.Setup(repo => repo.GetForUpdateAsync(company.Id, group.Id, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid _, Guid id, CancellationToken _) => queued.GetValueOrDefault(id));
        dispatches.Setup(repo => repo.HasEarlierPendingAsync(It.IsAny<GroupMessageDispatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GroupMessageDispatch message, CancellationToken _) => queued.Values.Any(item =>
                item.Status == GroupMessageStatus.Pending && item.Timestamp < message.Timestamp));
        service = new GroupMessageService(groups.Object, messages.Object, companies.Object, work.Object,
            dispatches.Object, NullLogger<GroupMessageService>.Instance, attachments.Object);
        attachments.Setup(repo => repo.GetMessageIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        dispatcher = new GroupMessageDispatcher(dispatches.Object, groups.Object, messages.Object, work.Object,
            notifier.Object, NullLogger<GroupMessageDispatcher>.Instance, attachments.Object);
    }

    [Fact]
    public async Task SendPersistsUnicodeAndReopensPersonalChatsBeforeDelivery()
    {
        group.SetArchived(receiver, true);
        group.SetMuted(receiver, true);
        var order = new List<string>();
        messages.Setup(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("message")).Returns(Task.CompletedTask);
        work.Setup(unit => unit.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("metadata")).ReturnsAsync(1);
        notifier.Setup(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
                It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("delivery")).Returns(Task.CompletedTask);

        var sent = await Send(sender, " Hello \U0001F600 ");

        Assert.Equal(GroupMessageStatus.Pending, sent.Status);
        Assert.Equal("Hello \U0001F600", queued[sent.MessageId].Content);
        Assert.True(group.Members.Single(member => member.UserId == receiver).IsArchived);
        Assert.Equal(0, group.LastMessageTimestamp);
        Assert.Equal(new[] { "metadata" }, order);
        await Process(sent);
        Assert.Equal(new[] { "metadata", "message", "metadata", "delivery", "metadata" }, order);
        Assert.False(group.Members.Single(member => member.UserId == receiver).IsArchived);
        Assert.True(group.Members.Single(member => member.UserId == receiver).IsMuted);
        notifier.Verify(item => item.MessageSentAsync(It.Is<GroupMessageDto>(dto => dto.Id == sent.MessageId), It.Is<IReadOnlyList<Guid>>(ids =>
            ids.Count == 3 && ids.Contains(receiver)), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(GroupMessageStatus.Saved, (await service.GetSendStatusAsync(company.Id, group.Id, sender, sent.MessageId)).Status);
    }

    [Fact]
    public async Task ImageUsesDurableOutboxAndRejectsMissingOrForeignUpload()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.SendImageAsync(company.Id, group.Id, sender, Guid.NewGuid()));
        var image = ChatAttachment.Create(Guid.NewGuid(), company.Id, sender, null, group.Id, "image/webp", 100);
        image.CompleteUpload();
        attachments.Setup(repo => repo.GetForUpdateAsync(image.Id, It.IsAny<CancellationToken>())).ReturnsAsync(image);
        attachments.Setup(repo => repo.GetMessageIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { image.Id });
        var result = await service.SendImageAsync(company.Id, group.Id, sender, image.Id);
        Assert.Equal(GroupMessageStatus.Pending, result.Status);
        Assert.Equal(result.Timestamp, image.MessageTimestamp);
        var expiry = image.ExpiresAtUtc;
        var retry = await service.SendImageAsync(company.Id, group.Id, sender, image.Id);
        Assert.Equal(result, retry);
        Assert.Equal(expiry, image.ExpiresAtUtc);
        Assert.Single(queued);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SendAsync(company.Id, group.Id, sender, image.Id, "Different"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SendImageAsync(company.Id, group.Id, receiver, image.Id));
        await Process(result);
        Assert.Equal(GroupMessageStatus.Saved, (await service.GetSendStatusAsync(company.Id, group.Id, sender, image.Id)).Status);
        notifier.Verify(item => item.MessageSentAsync(It.Is<GroupMessageDto>(dto => dto.AttachmentId == image.Id),
            It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task VoiceUsesOutboxAndCannotBeSentAsImage()
    {
        var voice = ChatAttachment.Create(Guid.NewGuid(), company.Id, sender, null, group.Id, "audio/mpeg", 100);
        voice.CompleteUpload();
        attachments.Setup(repo => repo.GetForUpdateAsync(voice.Id, It.IsAny<CancellationToken>())).ReturnsAsync(voice);
        attachments.Setup(repo => repo.GetMessageIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { voice.Id });
        var sent = await service.SendVoiceAsync(company.Id, group.Id, sender, voice.Id);
        var retry = await service.SendVoiceAsync(company.Id, group.Id, sender, voice.Id);
        Assert.Equal(sent, retry);
        Assert.Equal("Voice message", queued[voice.Id].Content);
        Assert.Single(queued);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SendImageAsync(company.Id, group.Id, sender, voice.Id));
        await Process(sent);
        notifier.Verify(item => item.MessageSentAsync(It.Is<GroupMessageDto>(dto => dto.AttachmentId == voice.Id && dto.Content == "Voice message"),
            It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemovedUserCannotSendOrReadAndDoesNotReceiveMessages()
    {
        group.RemoveMember(sender, third);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(third, "Denied"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetHistoryAsync(company.Id, group.Id, third));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetUnreadCountAsync(company.Id, group.Id, third));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.MarkAsReadAsync(company.Id, group.Id, third, 0));
        var sent = await Send(sender, "Allowed");
        await Process(sent);
        notifier.Verify(item => item.MessageSentAsync(It.Is<GroupMessageDto>(dto => dto.Id == sent.MessageId),
            It.Is<IReadOnlyList<Guid>>(ids => ids.Count == 2 && !ids.Contains(third)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task InputBoundsAndForeignCompanyAreRejectedBeforeStorage()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Send(sender, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => Send(sender, new string('x', 5001)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SendAsync(Guid.NewGuid(), group.Id, sender, Guid.NewGuid(), "Denied"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetHistoryAsync(company.Id, group.Id, sender, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetHistoryAsync(company.Id, group.Id, sender, 101));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetHistoryAsync(company.Id, group.Id, sender,
            cursor: new GroupMessageCursor(-1, Guid.NewGuid())));
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Never);
        var allowed = await Send(sender, new string('x', 5000));
        Assert.Equal(5000, queued[allowed.MessageId].Content.Length);
    }

    [Fact]
    public async Task StorageFailureDoesNotNotify()
    {
        messages.Setup(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Storage unavailable"));
        var sent = await Send(sender, "Hello");
        await Process(sent);
        Assert.Equal(GroupMessageStatus.Pending, queued[sent.MessageId].Status);
        Assert.Equal(1, queued[sent.MessageId].Attempts);
        Assert.Equal(0, group.LastMessageTimestamp);
        notifier.Verify(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CommitFailureDoesNotNotifyAndDeliveryFailureDoesNotResave()
    {
        work.Setup(unit => unit.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Func<CancellationToken, Task> action, CancellationToken ct) =>
            {
                await action(ct);
                throw new IOException("Commit failed");
            });
        await Assert.ThrowsAsync<IOException>(() => Send(sender, "Hello"));
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Never);
        notifier.Verify(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
            It.IsAny<CancellationToken>()), Times.Never);
        messages.Invocations.Clear();
        queued.Clear();
        work.Setup(unit => unit.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> action, CancellationToken ct) => action(ct));
        notifier.Setup(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("Delivery failed"));
        var sent = await Send(sender, "Hello");
        await Process(sent);
        Assert.Equal(GroupMessageStatus.Saved, queued[sent.MessageId].Status);
        Assert.False(queued[sent.MessageId].DeliveryCompleted);
        await Process(sent, DateTime.UtcNow.AddMinutes(1));
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotifierRechecksMembershipAfterCommitBeforeHubAndCircuitDelivery()
    {
        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        var delivered = new List<Guid>();
        using var allowed = registry.Subscribe(receiver, company.Id, _ => { }, _ => { }, _ => { }, _ => { },
            _ => { }, () => { }, _ => delivered.Add(receiver));
        using var removed = registry.Subscribe(third, company.Id, _ => { }, _ => { }, _ => { }, _ => { },
            _ => { }, () => { }, _ => delivered.Add(third));
        group.RemoveMember(sender, third);
        var clients = new Mock<IHubClients>();
        var proxy = new Mock<IClientProxy>();
        clients.Setup(item => item.Groups(It.Is<IReadOnlyList<string>>(ids => ids.Count == 2 &&
            ids.Contains(ChatHub.UserGroup(receiver)) && !ids.Contains(ChatHub.UserGroup(third))))).Returns(proxy.Object);
        var hub = new Mock<IHubContext<ChatHub>>();
        hub.SetupGet(item => item.Clients).Returns(clients.Object);
        var registrations = new ServiceCollection();
        registrations.AddScoped(_ => groups.Object);
        registrations.AddScoped(_ => companies.Object);
        registrations.AddScoped(_ => work.Object);
        using var provider = registrations.BuildServiceProvider();
        var live = new SignalRGroupMessageNotifier(hub.Object, registry,
            provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<SignalRGroupMessageNotifier>.Instance);
        var message = new GroupMessageDto(Guid.NewGuid(), company.Id, group.Id, sender, "Sender", "Hello", 100, DateTimeOffset.UtcNow);
        await live.MessageSentAsync(message, [sender, receiver, third]);
        proxy.Verify(item => item.SendCoreAsync("GroupMessageReceived",
            It.Is<object[]>(args => args.Length == 1 && Equals(args[0], message)), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(new[] { receiver }, delivered);
    }

    [Fact]
    public async Task HistoryReturnsCursorAndNewMembersCanReadOldMessages()
    {
        var items = Enumerable.Range(1, 3).Select(index => new GroupMessageDto(Guid.NewGuid(), company.Id,
            group.Id, sender, "Sender", $"Message {index}", 100 - index, DateTimeOffset.UtcNow)).ToArray();
        messages.Setup(repo => repo.GetHistoryAsync(company.Id, group.Id, 3, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(items);
        var page = await service.GetHistoryAsync(company.Id, group.Id, receiver, 2);
        Assert.Equal(2, page.Messages.Count);
        Assert.Equal(new GroupMessageCursor(items[1].Timestamp, items[1].Id), page.NextCursor);
    }

    [Fact]
    public async Task ReadWatermarkDoesNotGoBackwardsOrMarkFutureMessagesRead()
    {
        var sent = await Send(sender, "Hello");
        await Process(sent);
        await service.MarkAsReadAsync(company.Id, group.Id, receiver, sent.Timestamp);
        await service.MarkAsReadAsync(company.Id, group.Id, receiver, 0);
        Assert.Equal(sent.Timestamp, group.Members.Single(member => member.UserId == receiver).LastReadTimestamp);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.MarkAsReadAsync(company.Id, group.Id, receiver, sent.Timestamp + 1));
        messages.Setup(repo => repo.GetUnreadCountAsync(company.Id, group.Id, receiver, sent.Timestamp,
            It.IsAny<CancellationToken>())).ReturnsAsync(0);
        Assert.Equal(0, await service.GetUnreadCountAsync(company.Id, group.Id, receiver));
    }

    [Fact]
    public async Task RetryUsesStableIdentityAndRejectsDifferentContentOrSendOwnership()
    {
        var id = Guid.NewGuid();
        var first = await Send(sender, "Hello", id);
        var repeated = await Send(sender, "Hello", id);
        Assert.Equal(first, repeated);
        Assert.Single(queued);
        await Assert.ThrowsAsync<ArgumentException>(() => Send(sender, "Different", id));
        await Assert.ThrowsAsync<ArgumentException>(() => Send(receiver, "Hello", id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.GetSendStatusAsync(company.Id, group.Id, receiver, id));
        await Process(first);
        Assert.Empty(queued[id].Content);
        Assert.Equal(GroupMessageStatus.Saved, (await Send(sender, "Hello", id)).Status);
        Assert.Single(queued);
    }

    [Fact]
    public async Task LaterPendingSendCannotOvertakeFailedEarlierMessageButDeliveryFailureDoesNotBlockStorage()
    {
        var first = await Send(sender, "First");
        var second = await Send(sender, "Second");
        await Process(second);
        Assert.Equal(0, group.LastMessageTimestamp);
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Never);
        notifier.Setup(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("Delivery failed"));
        await Process(first);
        await Process(second);
        Assert.Equal(GroupMessageStatus.Saved, queued[first.MessageId].Status);
        Assert.Equal(GroupMessageStatus.Saved, queued[second.MessageId].Status);
        Assert.Equal(second.Timestamp, group.LastMessageTimestamp);
    }

    [Fact]
    public async Task ClosedGroupCancelsPendingMessageAndExpiredMessagesAreNotWritten()
    {
        var sent = await Send(sender, "Pending");
        group.RemoveMember(sender, third);
        group.RemoveMember(sender, receiver);
        group.RemoveMember(sender, sender);
        await Process(sent);
        Assert.Equal(GroupMessageStatus.Failed, queued[sent.MessageId].Status);
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExpiredPendingSendFailsWithoutExtendingRetention()
    {
        var sent = await Send(sender, "Pending");
        await Process(sent, DateTime.UtcNow.AddDays(31));
        Assert.Equal(GroupMessageStatus.Failed, queued[sent.MessageId].Status);
        Assert.Empty(queued[sent.MessageId].Content);
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CancellationAfterStorageLeavesSavedNotificationForRecovery()
    {
        var sent = await Send(sender, "Pending");
        notifier.Setup(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
            It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        await Assert.ThrowsAsync<OperationCanceledException>(() => Process(sent));
        Assert.Equal(GroupMessageStatus.Saved, queued[sent.MessageId].Status);
        Assert.False(queued[sent.MessageId].DeliveryCompleted);
        notifier.Setup(item => item.MessageSentAsync(It.IsAny<GroupMessageDto>(), It.IsAny<IReadOnlyList<Guid>>(),
            It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        await Process(sent);
        Assert.True(queued[sent.MessageId].DeliveryCompleted);
        messages.Verify(repo => repo.SaveAsync(It.IsAny<GroupMessageDto>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private Task<GroupMessageSendResult> Send(Guid user, string content, Guid? id = null) =>
        service.SendAsync(company.Id, group.Id, user, id ?? Guid.NewGuid(), content);

    private Task Process(GroupMessageSendResult sent, DateTime? now = null) =>
        dispatcher.ProcessAsync(company.Id, group.Id, sent.MessageId, now ?? DateTime.UtcNow);
}
