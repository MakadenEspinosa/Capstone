using ESEvents.Application.Chat;
using ESEvents.Web.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class ChatCircuitRegistryTests
{
    [Fact]
    public void PublishMessage_FailingSubscriber_StillDeliversToOtherCircuits()
    {
        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        var companyId = Guid.NewGuid();
        var senderId = Guid.NewGuid();
        var receiverId = Guid.NewGuid();
        var delivered = new List<Guid>();

        using var failing = Subscribe(registry, senderId, companyId, _ => throw new InvalidOperationException("circuit gone"));
        using var healthy = Subscribe(registry, receiverId, companyId, message => delivered.Add(message.Id));

        var message = new ChatMessageDto { Id = Guid.NewGuid(), CompanyId = companyId, SenderId = senderId, ReceiverId = receiverId };
        var exception = Record.Exception(() => registry.PublishMessage(message));

        Assert.Null(exception);
        Assert.Equal([message.Id], delivered);
    }

    private static IDisposable Subscribe(
        ChatCircuitRegistry registry, Guid userId, Guid companyId, Action<ChatMessageDto> onMessage) =>
        registry.Subscribe(userId, companyId, onMessage, _ => { }, _ => { }, _ => { }, _ => { }, () => { });

    [Fact]
    public void GroupDeliveryUsesExplicitRecipientsAndCompanyAndSurvivesFailingCircuit()
    {
        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        var company = Guid.NewGuid();
        var sender = Guid.NewGuid();
        var receiver = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        var delivered = new List<Guid>();
        IDisposable Register(Guid user, Guid tenant, Action<GroupMessageDto> callback) =>
            registry.Subscribe(user, tenant, _ => { }, _ => { }, _ => { }, _ => { }, _ => { }, () => { }, callback);
        using var failing = Register(sender, company, _ => throw new InvalidOperationException());
        using var healthy = Register(receiver, company, _ => delivered.Add(receiver));
        using var notMember = Register(outsider, company, _ => delivered.Add(outsider));
        using var otherCompany = Register(receiver, Guid.NewGuid(), _ => delivered.Add(Guid.Empty));
        var message = new GroupMessageDto(Guid.NewGuid(), company, Guid.NewGuid(), sender,
            "Sender", "Hello", 100, DateTimeOffset.UtcNow);
        registry.PublishGroupMessage(message, [sender, receiver]);
        Assert.Equal(new[] { receiver }, delivered);
        registry.Revoke(company, receiver);
        delivered.Clear();
        registry.PublishGroupMessage(message, [sender, receiver]);
        Assert.Empty(delivered);
    }

    [Fact]
    public void GroupRetryDeduplicatesSuccessfulCircuitsAndRetriesFailedCallbacks()
    {
        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        var company = Guid.NewGuid();
        var sender = Guid.NewGuid();
        var receiver = Guid.NewGuid();
        var healthyCount = 0;
        var failingCount = 0;
        using var healthy = registry.Subscribe(sender, company, _ => { }, _ => { }, _ => { }, _ => { },
            _ => { }, () => { }, _ => healthyCount++);
        using var failing = registry.Subscribe(receiver, company, _ => { }, _ => { }, _ => { }, _ => { },
            _ => { }, () => { }, _ =>
            {
                if (++failingCount == 1) throw new IOException("Disconnected callback");
            });
        var message = new GroupMessageDto(Guid.NewGuid(), company, Guid.NewGuid(), sender, "Sender", "Hello", 100, DateTimeOffset.UtcNow);
        Assert.False(registry.PublishGroupMessage(message, [sender, receiver]));
        Assert.True(registry.PublishGroupMessage(message, [sender, receiver]));
        Assert.True(registry.PublishGroupMessage(message, [sender, receiver]));
        Assert.Equal(1, healthyCount);
        Assert.Equal(2, failingCount);
    }
}
