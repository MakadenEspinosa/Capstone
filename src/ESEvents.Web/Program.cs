using System.Net;
using ESEvents.Application;
using ESEvents.Application.Chat;
using ESEvents.Infrastructure;
using ESEvents.Infrastructure.Identity;
using ESEvents.Web.Middleware;
using ESEvents.Web.Components;
using ESEvents.Web.Hubs;
using ESEvents.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMudServices();
builder.Services.AddSignalR();
builder.Services.AddSingleton<ChatCircuitRegistry>();
builder.Services.AddSingleton<CallCoordinator>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CallIceServers>();
builder.Services.AddScoped<CallService>();
builder.Services.AddScoped<IChatNotifier, SignalRChatNotifier>();
builder.Services.AddScoped<IGroupMessageNotifier, SignalRGroupMessageNotifier>();
builder.Services.AddScoped<ESEvents.Application.Companies.ICompanyAccessRevoker, SignalRCompanyAccessRevoker>();

builder.Services.AddScoped<ISignalRService, SignalRService>();
builder.Services.AddScoped<CircuitHandler, ChatCircuitHandler>();
builder.Services.AddScoped<IEventExportService, EventExportService>();
builder.Services.AddScoped<ProfileImageChangedNotifier>();
builder.Services.AddScoped<ProfileImageUploadService>();
builder.Services.AddSingleton<ChatImageProcessor>();
builder.Services.AddScoped<IChatImageUploadService, ChatImageUploadService>();
builder.Services.AddSingleton<ChatVoiceProcessor>();
builder.Services.AddScoped<ChatVoiceUploadService>();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddCookie(IdentityConstants.ApplicationScheme);
var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();

    foreach (var proxy in knownProxies)
    {
        if (!IPAddress.TryParse(proxy, out var address))
            throw new InvalidOperationException($"Configured forwarded-header proxy IP address '{proxy}' is invalid.");

        options.KnownProxies.Add(address);
    }
});
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo("/var/dpkeys"))
    .SetApplicationName("ESEvents");
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Administrator", policy => policy.RequireClaim("system_role", "Administrator")));
builder.Services.AddControllers();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = ".ESEvents.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
    options.Events.OnValidatePrincipal = async context =>
    {
        if (context.Principal is null)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }

        var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<ApplicationIdentityUser>>();
        var user = await userManager.GetUserAsync(context.Principal);
        if (user is null || user.Status != ESEvents.Domain.Users.UserStatus.Active)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        }
    };
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseForwardedHeaders();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseMiddleware<DomainExceptionMiddleware>();
app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
app.UseAuthentication();
app.UseMiddleware<AntiforgeryValidationMiddleware>();
app.UseAuthorization();
app.UseAntiforgery();

app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat");
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
