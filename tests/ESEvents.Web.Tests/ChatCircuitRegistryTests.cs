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
}
