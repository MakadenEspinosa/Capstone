using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ESEvents.Infrastructure.Persistence.Configurations;

internal sealed class ChatReportConfiguration : IEntityTypeConfiguration<ChatReport>
{
    public void Configure(EntityTypeBuilder<ChatReport> builder)
    {
        builder.ToTable("chat_reports");
        builder.HasKey(report => report.Id);
        builder.Property(report => report.ReporterName).HasMaxLength(301).IsRequired();
        builder.Property(report => report.ReportedUserName).HasMaxLength(301).IsRequired();
        builder.Property(report => report.Description).HasMaxLength(2000).IsRequired();
        builder.Property(report => report.ExcerptsJson).IsRequired();
        builder.Property(report => report.GroupName).HasMaxLength(GroupConversation.MaximumNameLength);
        builder.HasIndex(report => new { report.CompanyId, report.CreatedAtUtc });
        builder.HasOne<Company>().WithMany().HasForeignKey(report => report.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
