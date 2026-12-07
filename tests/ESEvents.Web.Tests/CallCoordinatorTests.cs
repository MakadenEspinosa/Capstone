using System.Security.Claims;
using ESEvents.Application.Companies;
using ESEvents.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ESEvents.Web.Tests;

public sealed class CallCoordinatorTests
{
    [Fact]
    public void FirstDeviceToAcceptOwnsCallAndOnlyParticipantsCanSignal()
    {
        var calls = new CallCoordinator(NullLogger<CallCoordinator>.Instance);
        var company = Guid.NewGuid();
        var caller = Guid.NewGuid();
        var callee = Guid.NewGuid();
        var callerEvents = new List<CallEvent>();
        var firstEvents = new List<CallEvent>();
        var secondEvents = new List<CallEvent>();
        var callerEndpoint = calls.Register(caller, company, callerEvents.Add);
        var first = calls.Register(callee, company, firstEvents.Add);
        var second = calls.Register(callee, company, secondEvents.Add);
        var outsider = calls.Register(Guid.NewGuid(), company, _ => { });
        var id = Guid.NewGuid();

        calls.Start(callerEndpoint, id, callee, "Caller", true);
        Assert.Equal("incoming", Assert.Single(firstEvents).Kind);
        Assert.Equal("incoming", Assert.Single(secondEvents).Kind);
        calls.Accept(first, id);

        Assert.Equal("accepted", Assert.Single(callerEvents).Kind);
        Assert.Equal("dismissed", secondEvents.Last().Kind);
        Assert.Throws<InvalidOperationException>(() => calls.Accept(second, id));
        Assert.Throws<UnauthorizedAccessException>(() => calls.Signal(outsider, id, "signal"));
        Assert.Throws<UnauthorizedAccessException>(() => calls.Signal(second, id, "signal"));
        Assert.Throws<ArgumentException>(() => calls.Signal(first, id, new string('x', 32769)));
        calls.Signal(first, id, "signal");
        Assert.Equal("signal", callerEvents.Last().Payload);
        calls.End(first, id);
        Assert.Equal("ended", callerEvents.Last().Kind);
    }

    [Fact]
    public void RevocationEndsCallAndNotifiesBothParties()
    {
        var calls = new CallCoordinator(NullLogger<CallCoordinator>.Instance);
        var company = Guid.NewGuid();
        var caller = Guid.NewGuid();
        var callee = Guid.NewGuid();
        var callerEvents = new List<CallEvent>();
        var calleeEvents = new List<CallEvent>();
        var callerEndpoint = calls.Register(caller, company, callerEvents.Add);
        var calleeEndpoint = calls.Register(callee, company, calleeEvents.Add);
        var id = Guid.NewGuid();
        calls.Start(callerEndpoint, id, callee, "Caller", false);
        calls.Accept(calleeEndpoint, id);

        calls.Revoke(company, callee);

        Assert.Equal("ended", callerEvents.Last().Kind);
        Assert.Equal("revoked", calleeEvents.Last().Kind);
        Assert.Throws<InvalidOperationException>(() => calls.Signal(calleeEndpoint, id, "signal"));
    }

    [Fact]
    public void UnavailableOrBusyUsersCannotBeCalled()
    {
        var calls = new CallCoordinator(NullLogger<CallCoordinator>.Instance);
        var company = Guid.NewGuid();
        var caller = Guid.NewGuid();
        var callee = Guid.NewGuid();
        var callerEndpoint = calls.Register(caller, company, _ => { });
        calls.Register(callee, Guid.NewGuid(), _ => { });
        Assert.Throws<InvalidOperationException>(() => calls.Start(callerEndpoint, Guid.NewGuid(), callee, "Caller", false));

        var calleeEndpoint = calls.Register(callee, company, _ => { });
        var id = Guid.NewGuid();
        calls.Start(callerEndpoint, id, callee, "Caller", false);
        Assert.Throws<InvalidOperationException>(() => calls.Start(calleeEndpoint, Guid.NewGuid(), caller, "Callee", false));
        calls.End(calleeEndpoint, id);
        calls.Start(callerEndpoint, Guid.NewGuid(), callee, "Caller", false);
    }

    [Fact]
    public async Task SimultaneousAcceptsOnlyAllowOneDevice()
    {
        var calls = new CallCoordinator(NullLogger<CallCoordinator>.Instance);
        var company = Guid.NewGuid();
        var callee = Guid.NewGuid();
        var callerEndpoint = calls.Register(Guid.NewGuid(), company, _ => { });
        var first = calls.Register(callee, company, _ => { });
        var second = calls.Register(callee, company, _ => { });
        var id = Guid.NewGuid();
        calls.Start(callerEndpoint, id, callee, "Caller", false);

        static bool TryAccept(CallCoordinator calls, Guid endpoint, Guid id)
        {
            try { calls.Accept(endpoint, id); return true; }
            catch (InvalidOperationException) { return false; }
        }

        var results = await Task.WhenAll(
            Task.Run(() => TryAccept(calls, first, id)),
            Task.Run(() => TryAccept(calls, second, id)));
        Assert.Single(results, result => result);
    }

    [Fact]
    public async Task CircuitDisconnectDuringRegistrationDoesNotLeaveAnEndpoint()
    {
        var user = Guid.NewGuid();
        var company = Guid.NewGuid();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var companies = new Mock<ICompanyService>();
        companies.Setup(c => c.GetCompanyIdsForUserAsync(user, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                started.SetResult();
                await release.Task;
                return (IReadOnlyList<Guid>)[company];
            });
        companies.Setup(c => c.IsMemberAsync(company, user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var auth = new Mock<AuthenticationStateProvider>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"));
        auth.Setup(a => a.GetAuthenticationStateAsync()).ReturnsAsync(new AuthenticationState(principal));
        var registrations = new ServiceCollection().AddScoped(_ => companies.Object);
        await using var provider = registrations.BuildServiceProvider();
        await using var service = new CallService(
            new CallCoordinator(NullLogger<CallCoordinator>.Instance),
            auth.Object, provider.GetRequiredService<IServiceScopeFactory>(),
            new CallIceServers(new ConfigurationBuilder().Build(), TimeProvider.System));

        var connect = service.ConnectAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.OnCircuitDown();
        release.SetResult();
        await connect;

        Assert.False(service.IsConnected);
    }

    [Fact]
    public async Task IceCredentialsAreNotIssuedForUsersOutsideTheCompany()
    {
        var user = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var company = Guid.NewGuid();
        var companies = new Mock<ICompanyService>();
        companies.Setup(c => c.GetCompanyIdsForUserAsync(user, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Guid>)[company]);
        companies.Setup(c => c.GetCompanyIdsForUserAsync(peer, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Guid>)[Guid.NewGuid()]);
        companies.Setup(c => c.IsMemberAsync(company, user, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var auth = new Mock<AuthenticationStateProvider>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"));
        auth.Setup(a => a.GetAuthenticationStateAsync()).ReturnsAsync(new AuthenticationState(principal));
        var registrations = new ServiceCollection().AddScoped(_ => companies.Object);
        await using var provider = registrations.BuildServiceProvider();
        await using var service = new CallService(
            new CallCoordinator(NullLogger<CallCoordinator>.Instance),
            auth.Object, provider.GetRequiredService<IServiceScopeFactory>(),
            new CallIceServers(new ConfigurationBuilder().Build(), TimeProvider.System));
        await service.ConnectAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetIceServersAsync(peer));
    }
}
