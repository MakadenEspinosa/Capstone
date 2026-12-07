using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ESEvents.Infrastructure.Persistence.Configurations;

internal sealed class GroupConversationConfiguration : IEntityTypeConfiguration<GroupConversation>
{
    public void Configure(EntityTypeBuilder<GroupConversation> builder)
    {
        builder.ToTable("group_conversations");
        builder.HasKey(group => group.Id);
        builder.HasAlternateKey(group => new { group.Id, group.CompanyId });
        builder.Property(group => group.Name).HasMaxLength(GroupConversation.MaximumNameLength).IsRequired();
        builder.HasOne<Company>().WithMany().HasForeignKey(group => group.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(group => group.Members).WithOne()
            .HasForeignKey(member => new { member.GroupId, member.CompanyId })
            .HasPrincipalKey(group => new { group.Id, group.CompanyId })
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(group => group.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class GroupConversationMemberConfiguration : IEntityTypeConfiguration<GroupConversationMember>
{
    public void Configure(EntityTypeBuilder<GroupConversationMember> builder)
    {
        builder.ToTable("group_conversation_members");
        builder.HasKey(member => new { member.GroupId, member.UserId });
        builder.HasOne<CompanyMember>().WithMany()
            .HasForeignKey(member => new { member.CompanyId, member.UserId })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(member => new { member.CompanyId, member.UserId });
    }
}
