using ESEvents.Domain.Chat;

namespace ESEvents.Domain.Tests;

public class GroupConversationTests
{
    [Fact]
    public void MembersCanManageGroupUpToFive()
    {
        var creator = Guid.NewGuid();
        var other = Guid.NewGuid();
        var group = GroupConversation.Create(Guid.NewGuid(), creator, "Team", [other, Guid.NewGuid()]);
        group.Rename(other, " New name ");
        group.AddMember(other, Guid.NewGuid());
        group.AddMember(other, Guid.NewGuid());
        Assert.Equal("New name", group.Name);
        Assert.Equal(5, group.Members.Count);
        Assert.Throws<InvalidOperationException>(() => group.AddMember(creator, Guid.NewGuid()));
        Assert.Throws<UnauthorizedAccessException>(() => group.AddMember(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void RemovedMembersLoseAccessAndEmptyGroupCloses()
    {
        var creator = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        var group = GroupConversation.Create(Guid.NewGuid(), creator, "Team", [second, third]);
        group.RemoveMember(second, creator);
        Assert.Throws<UnauthorizedAccessException>(() => group.Rename(creator, "Denied"));
        group.RemoveMember(second, third);
        group.RemoveMember(second, second);
        Assert.True(group.IsClosed);
        Assert.Throws<UnauthorizedAccessException>(() => group.AddMember(second, creator));
    }

    [Fact]
    public void CreateRejectsDuplicatesAndTooManyMembers()
    {
        var creator = Guid.NewGuid();
        var other = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() =>
            GroupConversation.Create(Guid.NewGuid(), creator, "Team", [other, other]));
        Assert.Throws<ArgumentException>(() =>
            GroupConversation.Create(Guid.NewGuid(), creator, "Team",
                [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]));
    }
}
