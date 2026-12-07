using ESEvents.Application.Abstractions;
using ESEvents.Domain.Departments;
using ESEvents.Domain.Chat;
using ESEvents.Domain.Companies;
using ESEvents.Domain.Events;
using ESEvents.Domain.Notifications;
using ESEvents.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace ESEvents.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationIdentityUser, IdentityRole<Guid>, Guid>(options), IUnitOfWork
{
    public DbSet<Event> Events => Set<Event>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Conversation> ChatConversations => Set<Conversation>();
    public DbSet<ChatReport> ChatReports => Set<ChatReport>();
    public DbSet<GroupConversation> GroupConversations => Set<GroupConversation>();
    public DbSet<GroupMessageDispatch> GroupMessageDispatches => Set<GroupMessageDispatch>();
    public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public async Task ExecuteInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        await using var transaction = await Database.BeginTransactionAsync(ct);
        await action(ct);
        await transaction.CommitAsync(ct);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
