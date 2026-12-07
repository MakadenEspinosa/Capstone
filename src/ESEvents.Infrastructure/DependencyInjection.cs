using ESEvents.Application.Abstractions;
using ESEvents.Application.Chat;
using ESEvents.Application.Companies;
using ESEvents.Application.Departments;
using ESEvents.Application.Events;
using ESEvents.Application.Notifications;
using ESEvents.Application.Users;
using ESEvents.Infrastructure.Identity;
using ESEvents.Infrastructure.Mail;
using ESEvents.Infrastructure.Persistence;
using ESEvents.Infrastructure.Persistence.Cassandra;
using ESEvents.Infrastructure.Persistence.Chat;
using ESEvents.Infrastructure.Persistence.Companies;
using ESEvents.Infrastructure.Security;
using ESEvents.Infrastructure.Storage;
using Amazon;
using Amazon.S3;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ESEvents.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(config.GetConnectionString("Default")));
        services.AddIdentityCore<ApplicationIdentityUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddSignInManager()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();
        services.AddScoped<IUserClaimsPrincipalFactory<ApplicationIdentityUser>, ApplicationUserClaimsPrincipalFactory>();
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddHostedService<DatabaseMigrationService>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IDepartmentRepository, DepartmentRepository>();
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IOutboxRepository, OutboxRepository>();
        services.Configure<EmailOptions>(config.GetSection("Email"));
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddHostedService<OutboxProcessor>();
        services.AddScoped<IPasswordHasher, IdentityPasswordHasher>();
        services.Configure<ProfileImageStorageOptions>(config.GetSection("ProfileImages"));
        var imageProvider = config["ProfileImages:Provider"] ?? "InMemory";
        if (imageProvider.Equals("S3", StringComparison.OrdinalIgnoreCase))
        {
            var bucketName = config["ProfileImages:BucketName"];
            var regionName = config["ProfileImages:Region"];
            if (string.IsNullOrWhiteSpace(bucketName) || string.IsNullOrWhiteSpace(regionName))
                throw new InvalidOperationException("S3 profile image storage requires a bucket name and region.");

            services.AddSingleton<IAmazonS3>(_ =>
                new AmazonS3Client(RegionEndpoint.GetBySystemName(regionName)));
            services.AddSingleton<IProfileImageStorage, S3ProfileImageStorage>();
        }
        else if (imageProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IProfileImageStorage, InMemoryProfileImageStorage>();
        }
        else
        {
            throw new InvalidOperationException($"Unsupported profile image storage provider '{imageProvider}'.");
        }
        
        // Add Cassandra services for chat logs
        services.AddSingleton<CassandraSessionFactory>();
        services.AddSingleton<CassandraSchemaInitializer>();
        services.AddHealthChecks().AddCheck<CassandraHealthCheck>("Cassandra");
        services.AddHostedService<CassandraStartupService>();
        
        // Register Chat repository
        services.AddScoped<IChatRepository, ChatRepository>();
        services.AddScoped<IChatConversationRepository, ChatConversationRepository>();
        services.AddScoped<IChatReportRepository, ChatReportRepository>();
        services.AddScoped<IGroupConversationRepository, GroupConversationRepository>();
        services.AddScoped<IGroupMessageRepository, GroupMessageRepository>();
        services.AddScoped<IGroupMessageDispatchRepository, GroupMessageDispatchRepository>();
        services.AddScoped<IChatAttachmentRepository, ChatAttachmentRepository>();
        var attachmentProvider = config["ChatAttachments:Provider"] ?? "Local";
        if (attachmentProvider.Equals("Local", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IChatAttachmentStorage>(new LocalChatAttachmentStorage(
                config["ChatAttachments:LocalPath"] ?? Path.Combine(AppContext.BaseDirectory, "private-chat-attachments")));
        }
        else if (attachmentProvider.Equals("S3", StringComparison.OrdinalIgnoreCase))
        {
            var bucket = config["ChatAttachments:BucketName"];
            var region = config["ChatAttachments:Region"];
            if (string.IsNullOrWhiteSpace(bucket) || string.IsNullOrWhiteSpace(region))
                throw new InvalidOperationException("S3 chat attachments require a bucket name and region.");
            services.AddSingleton<IChatAttachmentStorage>(_ => new S3ChatAttachmentStorage(
                new AmazonS3Client(RegionEndpoint.GetBySystemName(region)), bucket));
        }
        else throw new InvalidOperationException($"Unsupported chat attachment provider '{attachmentProvider}'.");
        services.AddHostedService<ChatAttachmentCleanupProcessor>();
        services.AddHostedService<GroupMessageOutboxProcessor>();
        services.AddScoped<ICompanyRepository, CompanyRepository>();
        
        return services;
    }
}
