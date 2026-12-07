using ESEvents.Application.Chat;
using ESEvents.Application.Abstractions;
using Moq;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ChatServiceTests
{
    private readonly Guid _companyId = Guid.NewGuid();
    private readonly Guid _senderId = Guid.NewGuid();
    private readonly Guid _receiverId = Guid.NewGuid();
    private readonly FakeCompanyService _companies;
    private readonly FakeChatRepository _messages = new();
    private readonly FakeConversationRepository _conversations = new();
    private readonly FakeChatNotifier _notifier = new();
    private readonly ChatService _service;
    private readonly Mock<IChatAttachmentRepository> _attachments = new();
    private readonly Mock<IUnitOfWork> _work = new();

    public ChatServiceTests()
    {
        _companies = new FakeCompanyService(_companyId, _senderId, _receiverId);
        _attachments.Setup(repo => repo.GetMessageIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _work.Setup(unit => unit.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> action, CancellationToken ct) => action(ct));
        _service = new ChatService(
            _messages,
            _conversations,
            _companies,
            _notifier,
            NullLogger<ChatService>.Instance, _attachments.Object, _work.Object);
    }

    [Fact]
    public async Task CreateConversation_IsIdempotentForACompanyUserPair()
    {
        var first = await _service.CreateConversationAsync(_companyId, _senderId, _receiverId);
        var second = await _service.CreateConversationAsync(_companyId, _receiverId, _senderId);

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.Conversation.Id, second.Conversation.Id);
        Assert.Equal(_receiverId, first.Conversation.OtherUserId);
        Assert.Single(_conversations.Store);
    }

    [Fact]
    public async Task ImageRetryPreservesIdentityTimestampAndHistoryReference()
    {
        var attachment = ChatAttachment.Create(Guid.NewGuid(), _companyId, _senderId, _receiverId, null, "image/webp", 100);
        attachment.CompleteUpload();
        _attachments.Setup(repo => repo.GetForUpdateAsync(attachment.Id, It.IsAny<CancellationToken>())).ReturnsAsync(attachment);
        _attachments.Setup(repo => repo.GetMessageIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { attachment.Id });
        var first = await _service.SendImageAsync(_companyId, _senderId, _receiverId, attachment.Id);
        var retry = await _service.SendImageAsync(_companyId, _senderId, _receiverId, attachment.Id);
        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(first.MessageTimestamp, retry.MessageTimestamp);
        Assert.Single(_messages.Store);
        Assert.Equal(attachment.Id, Assert.Single((await _service.GetConversationAsync(_companyId, _receiverId, _senderId)).Messages).AttachmentId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.SendImageAsync(_companyId, _receiverId, _senderId, attachment.Id));
    }

    [Fact]
    public async Task VoiceRetryPreservesIdentityAndRejectsImageSend()
    {
        var attachment = ChatAttachment.Create(Guid.NewGuid(), _companyId, _senderId, _receiverId, null, "audio/mpeg", 100);
        attachment.CompleteUpload();
        _attachments.Setup(repo => repo.GetForUpdateAsync(attachment.Id, It.IsAny<CancellationToken>())).ReturnsAsync(attachment);
        var first = await _service.SendVoiceAsync(_companyId, _senderId, _receiverId, attachment.Id);
        var retry = await _service.SendVoiceAsync(_companyId, _senderId, _receiverId, attachment.Id);
        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(first.MessageTimestamp, retry.MessageTimestamp);
        Assert.Equal("Voice message", first.Content);
        Assert.Single(_messages.Store);
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SendImageAsync(_companyId, _senderId, _receiverId, attachment.Id));
    }

    [Fact]
    public async Task SendMessage_PersistsThenNotifiesBothParticipants()
    {
        await _service.CreateConversationAsync(_companyId, _senderId, _receiverId);

        var sent = await _service.SendMessageAsync(
            _companyId, _senderId, _receiverId, "  Hello team  ");

        var stored = Assert.Single(_messages.Store);
        var notification = Assert.Single(_notifier.Sent);
        Assert.Equal(stored.Id, sent.Id);
        Assert.Equal("Hello team", sent.Content);
        Assert.Equal(_senderId, notification.Message.SenderId);
        Assert.Equal(_receiverId, notification.Message.ReceiverId);
        Assert.Equal(1, notification.UnreadCount);
    }

    [Theory]
    [InlineData("\U0001F60D")]
    [InlineData("Text \U0001F469\u200D\U0001F4BB \U0001F525")]
    public async Task UnicodeMessage_IsPreservedInHistoryAndConversationPreview(string content)
    {
        await _service.SendMessageAsync(_companyId, _senderId, _receiverId, content);

        var history = await _service.GetConversationAsync(_companyId, _receiverId, _senderId);
        var conversations = await _service.GetConversationsAsync(_companyId, _receiverId);

        Assert.Equal(content, Assert.Single(history.Messages).Content);
        Assert.Equal(content, Assert.Single(conversations).LastMessagePreview);
        Assert.Equal(content, Assert.Single(_notifier.Sent).Message.Content);
    }

    [Fact]
    public async Task SendMessage_RejectsRecipientOutsideCompanyBeforeWriting()
    {
        var outsider = Guid.NewGuid();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.SendMessageAsync(_companyId, _senderId, outsider, "No access"));

        Assert.Empty(_messages.Store);
        Assert.Empty(_notifier.Sent);
    }

    [Fact]
    public async Task MarkAsRead_RemovesUnreadAndNotifiesParticipants()
    {
        await _service.SendMessageAsync(_companyId, _senderId, _receiverId, "Hello");

        await _service.MarkAsReadAsync(_companyId, _receiverId, _senderId);

        Assert.Equal(0, await _service.GetUnreadCountAsync(_companyId, _receiverId));
        Assert.Equal((_companyId, _receiverId, _senderId), Assert.Single(_notifier.Read));
    }

    [Fact]
    public async Task Close_IsPersonal_AndNewMessageReopensWithHistory()
    {
        await _service.SendMessageAsync(_companyId, _senderId, _receiverId, "Before closing");
        await _service.CloseConversationAsync(_companyId, _senderId, _receiverId);
        Assert.Empty(await _service.GetConversationsAsync(_companyId, _senderId));
        Assert.Single(await _service.GetConversationsAsync(_companyId, _receiverId));

        await _service.SendMessageAsync(_companyId, _receiverId, _senderId, "After closing");
        Assert.Single(await _service.GetConversationsAsync(_companyId, _senderId));
        Assert.Equal(2, (await _service.GetConversationAsync(_companyId, _senderId, _receiverId)).Messages.Count);
    }

    [Fact]
    public async Task Mute_IsPersonalAndPersistsAcrossClosingAndReopening()
    {
        await _service.CreateConversationAsync(_companyId, _senderId, _receiverId);
        await _service.SetConversationMutedAsync(_companyId, _senderId, _receiverId, true);
        await _service.CloseConversationAsync(_companyId, _senderId, _receiverId);
        await _service.SendMessageAsync(_companyId, _receiverId, _senderId, "Hello");
        Assert.True(Assert.Single(await _service.GetConversationsAsync(_companyId, _senderId)).IsMuted);
        Assert.False(Assert.Single(await _service.GetConversationsAsync(_companyId, _receiverId)).IsMuted);
        await _service.SetConversationMutedAsync(_companyId, _senderId, _receiverId, false);
        Assert.False(Assert.Single(await _service.GetConversationsAsync(_companyId, _senderId)).IsMuted);
    }

    [Fact]
    public async Task ConversationSettings_RejectUsersOutsideCompany()
    {
        var outsider = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.CloseConversationAsync(_companyId, outsider, _senderId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _service.SetConversationMutedAsync(_companyId, outsider, _senderId, true));
    }

    private sealed class FakeCompanyService(Guid companyId, params Guid[] members) : ICompanyService
    {
        public Task<CompanyDto> JoinAsync(string code, Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> RotateCodeAsync(Guid id, Guid requesterId, bool administratorCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddByEmailAsync(Guid id, Guid requesterId, string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ChangeRoleAsync(Guid id, Guid requesterId, Guid userId, bool administrator, CancellationToken ct = default) => throw new NotSupportedException();
        public Task TransferOwnershipAsync(Guid id, Guid requesterId, Guid successorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RecoverOwnershipAsync(Guid id, Guid requesterId, Guid newOwnerId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<CompanyManagementMemberDto>> GetManagementMembersAsync(Guid id, Guid requesterId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CompanyDto> CreateAsync(string name, Guid creatorId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompanyDto?> GetAsync(Guid id, Guid requesterId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CompanyDto>> GetForUserAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompanyDto>>([]);

        public async Task<IReadOnlyList<CompanyMemberDto>> GetMembersAsync(
            Guid id, Guid requesterId, CancellationToken ct = default)
        {
            if (!await IsMemberAsync(id, requesterId, ct))
                throw new UnauthorizedAccessException();
            return members.Where(member => member != requesterId)
                .Select((member, index) => new CompanyMemberDto(member, $"User{index}", "Test"))
                .ToArray();
        }

        public Task<CompanyDto?> AddMemberAsync(Guid id, Guid userId, Guid requesterId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompanyDto?> RemoveMemberAsync(Guid id, Guid userId, Guid requesterId,
            IReadOnlyList<EventOrganizerReplacement> replacements, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MemberRemovalRequirement>> GetMemberRemovalRequirementsAsync(
            Guid id, Guid userId, Guid requesterId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RecoverLegacyEventAsync(Guid eventId, Guid companyId, Guid requesterId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task RecoverLegacyDepartmentAsync(Guid departmentId, Guid companyId, Guid requesterId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetCompanyIdsForUserAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>(members.Contains(userId) ? [companyId] : []);

        public Task<bool> IsMemberAsync(Guid id, Guid userId, CancellationToken ct = default) =>
            Task.FromResult(id == companyId && members.Contains(userId));
    }

    private sealed class FakeChatRepository : IChatRepository
    {
        public List<ChatMessage> Store { get; } = [];

        public Task<ChatMessage?> GetMessageAsync(Guid companyId, Guid userId1, Guid userId2,
            long timestamp, Guid messageId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Store.FirstOrDefault(message => message.CompanyId == companyId &&
                ((message.SenderId == userId1 && message.ReceiverId == userId2) ||
                 (message.SenderId == userId2 && message.ReceiverId == userId1)) &&
                message.MessageTimestamp == timestamp && message.Id == messageId));

        public Task SaveMessageAsync(ChatMessage message, CancellationToken ct = default)
        {
            Store.Add(message);
            return Task.CompletedTask;
        }

        public Task<IList<ChatMessage>> GetConversationAsync(
            Guid companyId, Guid userId1, Guid userId2, int pageSize = 50, long? pageToken = null,
            CancellationToken ct = default)
        {
            var result = Store.Where(message =>
                    message.CompanyId == companyId &&
                    ((message.SenderId == userId1 && message.ReceiverId == userId2) ||
                     (message.SenderId == userId2 && message.ReceiverId == userId1)) &&
                    (!pageToken.HasValue || message.MessageTimestamp < pageToken))
                .OrderByDescending(message => message.MessageTimestamp)
                .Take(pageSize)
                .ToList();
            return Task.FromResult<IList<ChatMessage>>(result);
        }

        public Task<int> GetUnreadCountAsync(
            Guid companyId, Guid receiverId, Guid? senderId = null, CancellationToken ct = default) =>
            Task.FromResult(Store.Count(message =>
                message.CompanyId == companyId &&
                message.ReceiverId == receiverId &&
                !message.IsRead &&
                (!senderId.HasValue || message.SenderId == senderId)));

        public Task MarkAsReadAsync(
            Guid companyId, Guid receiverId, Guid senderId, CancellationToken ct = default)
        {
            foreach (var message in Store.Where(message =>
                         message.CompanyId == companyId &&
                         message.ReceiverId == receiverId &&
                         message.SenderId == senderId))
                message.MarkAsRead();
            return Task.CompletedTask;
        }

        public Task<IList<ChatMessage>> GetSentMessagesAsync(
            Guid companyId, Guid senderId, int pageSize = 50, long? pageToken = null,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteMessageAsync(
            Guid companyId, Guid messageId, Guid userId1, Guid userId2, long messageTimestamp,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IList<ChatMessage>> GetUnreadMessagesAsync(
            Guid companyId, Guid receiverId, int pageSize = 50, long? pageToken = null,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Dictionary<Guid, int>> GetUnreadBySenderAsync(
            Guid companyId, Guid receiverId, CancellationToken ct = default) =>
            Task.FromResult(Store.Where(message =>
                    message.CompanyId == companyId && message.ReceiverId == receiverId && !message.IsRead)
                .GroupBy(message => message.SenderId)
                .ToDictionary(group => group.Key, group => group.Count()));
    }

    private sealed class FakeConversationRepository : IChatConversationRepository
    {
        public List<Conversation> Store { get; } = [];

        public Task<Conversation?> GetAsync(
            Guid companyId, Guid userId1, Guid userId2, CancellationToken ct = default) =>
            Task.FromResult(Store.FirstOrDefault(conversation =>
                conversation.CompanyId == companyId &&
                conversation.UserId1 == userId1 &&
                conversation.UserId2 == userId2));

        public async Task<Conversation> GetOrCreateAsync(
            Guid companyId, Guid userId1, Guid userId2, CancellationToken ct = default)
        {
            var existing = await GetAsync(companyId, userId1, userId2, ct);
            if (existing is not null) return existing;
            var created = Conversation.Create(companyId, userId1, userId2);
            Store.Add(created);
            return created;
        }

        public Task<IReadOnlyList<Conversation>> GetForUserAsync(
            Guid companyId, Guid userId, bool includeArchived, int pageSize, int pageNumber,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Conversation>>(Store.Where(conversation =>
                    conversation.CompanyId == companyId &&
                    (conversation.UserId1 == userId || conversation.UserId2 == userId) &&
                    (includeArchived || !conversation.IsArchived(userId)))
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .ToArray());

        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeChatNotifier : IChatNotifier
    {
        public List<(ChatMessageDto Message, int UnreadCount)> Sent { get; } = [];
        public List<(Guid CompanyId, Guid ReaderId, Guid SenderId)> Read { get; } = [];

        public Task MessageSentAsync(ChatMessageDto message, int unreadCount, CancellationToken ct = default)
        {
            Sent.Add((message, unreadCount));
            return Task.CompletedTask;
        }

        public Task MessagesReadAsync(
            Guid companyId, Guid readerId, Guid senderId, CancellationToken ct = default)
        {
            Read.Add((companyId, readerId, senderId));
            return Task.CompletedTask;
        }

        public Task UserTypingAsync(Guid companyId, Guid senderId, Guid recipientId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
