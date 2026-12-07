using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Domain.Chat;
using ESEvents.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class SignalRServiceTests
{
    [Fact]
    public async Task CircuitReconnect_RestoresChatSubscriptionAndConnectionState()
    {
        var (service, userId, companyId) = CreateService();
        var stateChanges = new List<bool>();
        service.OnConnectionStateChanged += stateChanges.Add;

        await service.ConnectAsync(userId, companyId);
        await service.OnCircuitConnectionDownAsync();
        Assert.False(service.IsConnected);

        await service.OnCircuitConnectionUpAsync();

        Assert.True(service.IsConnected);
        Assert.Equal([true, false, true], stateChanges);
    }

    [Fact]
    public async Task Dispose_ReleasesSubscriptionWithoutNotifyingScopeBoundSubscribers()
    {
        var (service, userId, companyId) = CreateService();
        var stateChanges = new List<bool>();
        service.OnConnectionStateChanged += stateChanges.Add;
        await service.ConnectAsync(userId, companyId);

        await service.DisposeAsync();

        Assert.False(service.IsConnected);
        Assert.Equal([true], stateChanges);
    }

    [Fact]
    public async Task CircuitReconnect_DoesNotRestoreAfterChatWasExplicitlyDisconnected()
    {
        var (service, userId, companyId) = CreateService();

        await service.ConnectAsync(userId, companyId);
        await service.OnCircuitConnectionDownAsync();
        await service.DisconnectAsync();
        await service.OnCircuitConnectionUpAsync();

        Assert.False(service.IsConnected);
    }

    [Fact]
    public async Task SendMessage_WhenDisconnected_IsRejected()
    {
        var (service, userId, companyId) = CreateService();
        await service.ConnectAsync(userId, companyId);
        await service.OnCircuitConnectionDownAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendMessageAsync(companyId, Guid.NewGuid(), "\U0001F60D"));
    }

    [Fact]
    public async Task TypingAndSending_UseIndependentScopesWhenOverlapping()
    {
        var userId = Guid.NewGuid();
        var receiverId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var typingStarted = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTyping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid sendScope = Guid.Empty;

        var services = new ServiceCollection();
        services.AddScoped<ScopeMarker>();
        services.AddScoped<ICompanyService>(provider =>
        {
            var marker = provider.GetRequiredService<ScopeMarker>();
            var companies = new Mock<ICompanyService>();
            companies.Setup(service => service.GetCompanyIdsForUserAsync(userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyList<Guid>)[companyId]);
            companies.Setup(service => service.IsMemberAsync(companyId, userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            companies.Setup(service => service.IsMemberAsync(companyId, receiverId, It.IsAny<CancellationToken>()))
                .Returns(async () =>
                {
                    typingStarted.TrySetResult(marker.Id);
                    await releaseTyping.Task;
                    return true;
                });
            return companies.Object;
        });
        services.AddScoped<IChatService>(provider =>
        {
            var marker = provider.GetRequiredService<ScopeMarker>();
            var chat = new Mock<IChatService>();
            chat.Setup(service => service.SendMessageAsync(
                    companyId, userId, receiverId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    sendScope = marker.Id;
                    return new ChatMessageDto();
                });
            return chat.Object;
        });
        services.AddScoped(_ => new Mock<IChatNotifier>().Object);
        await using var provider = services.BuildServiceProvider();
        var service = new SignalRService(
            new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SignalRService>.Instance);
        await service.ConnectAsync(userId, companyId);

        var typing = service.BroadcastTypingAsync(companyId, receiverId);
        var typingScope = await typingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await service.SendMessageAsync(companyId, receiverId, "\U0001F60D");
            Assert.NotEqual(Guid.Empty, sendScope);
            Assert.NotEqual(typingScope, sendScope);
        }
        finally
        {
            releaseTyping.SetResult();
            await typing;
        }
    }

    private sealed class ScopeMarker
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    [Fact]
    public async Task GroupSendAndReadUseAuthenticatedUserAndSeparateScopesAndDistinctEvents()
    {
        var userId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var groupId = Guid.NewGuid();
        var companies = new Mock<ICompanyService>();
        companies.Setup(item => item.GetCompanyIdsForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Guid>)[companyId]);
        companies.Setup(item => item.IsMemberAsync(companyId, userId, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var usedScopes = new List<Guid>();
        var groups = new Mock<IGroupMessageService>();
        var message = new GroupMessageDto(Guid.NewGuid(), companyId, groupId, userId, "Sender", "Hello", 100, DateTimeOffset.UtcNow);
        var result = new GroupMessageSendResult(message.Id, GroupMessageStatus.Pending, 100, false, null);
        groups.Setup(item => item.SendAsync(companyId, groupId, userId, message.Id, "Hello", It.IsAny<CancellationToken>())).ReturnsAsync(result);
        var registrations = new ServiceCollection();
        registrations.AddScoped<ScopeMarker>();
        registrations.AddScoped(_ => companies.Object);
        registrations.AddScoped<IGroupMessageService>(sp =>
        {
            usedScopes.Add(sp.GetRequiredService<ScopeMarker>().Id);
            return groups.Object;
        });
        await using var provider = registrations.BuildServiceProvider();
        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        await using var service = new SignalRService(registry, provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SignalRService>.Instance);
        var delivered = new List<GroupMessageDto>();
        var directDelivered = new List<ChatMessageDto>();
        service.OnGroupMessageReceived += delivered.Add;
        service.OnMessageReceived += directDelivered.Add;
        await service.ConnectAsync(userId, companyId);
        Assert.Equal(result, await service.SendGroupMessageAsync(companyId, groupId, message.Id, "Hello"));
        await service.MarkGroupAsReadAsync(companyId, groupId, 100);
        groups.Verify(item => item.MarkAsReadAsync(companyId, groupId, userId, 100, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(2, usedScopes.Distinct().Count());
        registry.PublishGroupMessage(message, [userId]);
        Assert.Equal(new[] { message }, delivered);
        Assert.Empty(directDelivered);
        await service.DisconnectAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendGroupMessageAsync(companyId, groupId, Guid.NewGuid(), "Denied"));
    }

    private static (SignalRService Service, Guid UserId, Guid CompanyId) CreateService()
    {
        var userId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var companies = new Mock<ICompanyService>();
        companies.Setup(service => service.GetCompanyIdsForUserAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Guid>)[companyId]);
        companies.Setup(service => service.IsMemberAsync(companyId, userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var services = new ServiceCollection();
        services.AddScoped(_ => companies.Object);
        services.AddScoped(_ => new Mock<IChatService>().Object);
        services.AddScoped(_ => new Mock<IChatNotifier>().Object);
        var provider = services.BuildServiceProvider();
        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        var service = new SignalRService(
            registry,
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SignalRService>.Instance);

        return (service, userId, companyId);
    }
}
