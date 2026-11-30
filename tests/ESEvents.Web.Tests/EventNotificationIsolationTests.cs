using ESEvents.Application.Events;
using ESEvents.Application.Notifications;
using ESEvents.Application.Users;
using ESEvents.Domain.Events;
using ESEvents.Domain.Notifications;
using ESEvents.Domain.Users;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class EventNotificationIsolationTests
{
    [Fact]
    public async Task Invite_StoresCompanyAndRecipientForDeliveryAuthorization()
    {
        var users = new Mock<IUserRepository>();
        var outbox = new Mock<IOutboxRepository>();
        var actor = User.Register(Email.Create("actor@example.test"), "hash", UserProfile.Create("Actor", "Name"));
        var recipient = User.Register(Email.Create("recipient@example.test"), "hash", UserProfile.Create("Recipient", "Name"));
        var companyId = Guid.NewGuid();
        var start = DateTimeOffset.UtcNow;
        var item = Event.Create("Meeting", start, start.AddHours(1), false, actor.Id, companyId: companyId);
        users.Setup(u => u.GetByIdAsync(actor.Id, It.IsAny<CancellationToken>())).ReturnsAsync(actor);
        users.Setup(u => u.GetByIdsAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([recipient]);

        await new EventNotifier(outbox.Object, users.Object).NotifyInvitedAsync(item, actor.Id, [recipient.Id]);

        outbox.Verify(o => o.AddAsync(It.Is<OutboxMessage>(m =>
            m.CompanyId == companyId && m.RecipientUserId == recipient.Id &&
            m.RecipientEmail == recipient.Email.Value), It.IsAny<CancellationToken>()), Times.Once);
    }
}
