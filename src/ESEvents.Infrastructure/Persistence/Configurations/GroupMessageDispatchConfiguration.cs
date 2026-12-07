using ESEvents.Domain.Chat;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ESEvents.Infrastructure.Persistence.Configurations;

internal sealed class GroupMessageDispatchConfiguration : IEntityTypeConfiguration<GroupMessageDispatch>
{
    public void Configure(EntityTypeBuilder<GroupMessageDispatch> builder)
    {
        builder.ToTable("group_message_dispatches");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Content).HasMaxLength(5000).IsRequired();
        builder.Property(message => message.ContentHash).HasMaxLength(64).IsRequired();
        builder.Property(message => message.SenderName).HasMaxLength(500).IsRequired();
        builder.Property(message => message.LastError).HasMaxLength(500);
        builder.HasOne<GroupConversation>().WithMany()
            .HasForeignKey(message => new { message.GroupId, message.CompanyId })
            .HasPrincipalKey(group => new { group.Id, group.CompanyId })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(message => new { message.CompanyId, message.GroupId, message.Timestamp }).IsUnique();
        builder.HasIndex(message => new { message.Status, message.DeliveryCompleted, message.NextAttemptAtUtc });
    }
}
