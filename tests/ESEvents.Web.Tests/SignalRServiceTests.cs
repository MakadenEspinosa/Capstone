using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Web.Services;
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
    public async Task CircuitReconnect_DoesNotRestoreAfterChatWasExplicitlyDisconnected()
    {
        var (service, userId, companyId) = CreateService();

        await service.ConnectAsync(userId, companyId);
        await service.OnCircuitConnectionDownAsync();
        await service.DisconnectAsync();
        await service.OnCircuitConnectionUpAsync();

        Assert.False(service.IsConnected);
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

        var registry = new ChatCircuitRegistry(NullLogger<ChatCircuitRegistry>.Instance);
        var service = new SignalRService(
            registry,
            new Mock<IChatService>().Object,
            companies.Object,
            new Mock<IChatNotifier>().Object,
            NullLogger<SignalRService>.Instance);

        return (service, userId, companyId);
    }
}
