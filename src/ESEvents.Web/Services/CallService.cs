using System.Security.Claims;
using ESEvents.Application.Companies;
using ESEvents.Application.Users;
using Microsoft.AspNetCore.Components.Authorization;

namespace ESEvents.Web.Services;

public sealed class CallService(
    CallCoordinator coordinator,
    AuthenticationStateProvider authentication,
    IServiceScopeFactory scopes,
    CallIceServers iceServers) : IAsyncDisposable
{
    private Guid endpointId;
    private Guid userId;
    private Guid companyId;
    private bool reconnect;
    private readonly SemaphoreSlim connectionLock = new(1, 1);
    private readonly object stateLock = new();
    private int connectionGeneration;

    public event Action<CallEvent>? EventReceived;
    public event Action<Guid, string, bool>? StartRequested;
    public bool IsConnected
    {
        get { lock (stateLock) return endpointId != Guid.Empty; }
    }

    public void RequestStart(Guid recipientId, string recipientName, bool video) =>
        StartRequested?.Invoke(recipientId, recipientName, video);

    public async Task ConnectAsync()
    {
        await connectionLock.WaitAsync();
        try
        {
            if (IsConnected) return;
            int generation;
            lock (stateLock) generation = connectionGeneration;
            var state = await authentication.GetAuthenticationStateAsync();
            if (state.User.Identity?.IsAuthenticated != true ||
                !Guid.TryParse(state.User.FindFirstValue(ClaimTypes.NameIdentifier), out userId)) return;
            await using var scope = scopes.CreateAsyncScope();
            var companies = scope.ServiceProvider.GetRequiredService<ICompanyService>();
            var ids = await companies.GetCompanyIdsForUserAsync(userId);
            if (ids.Count != 1 || !await companies.IsMemberAsync(ids[0], userId)) return;
            lock (stateLock)
            {
                if (generation != connectionGeneration) return;
                companyId = ids[0];
                endpointId = coordinator.Register(userId, companyId, HandleEvent);
            }
        }
        finally { connectionLock.Release(); }
    }

    public async Task StartAsync(Guid callId, Guid recipientId, bool video)
    {
        await EnsureMembersAsync(recipientId);
        await using var scope = scopes.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<IUserService>().GetAsync(userId, userId)
            ?? throw new InvalidOperationException("Your account is unavailable.");
        coordinator.Start(GetEndpoint(), callId, recipientId, $"{user.FirstName} {user.LastName}".Trim(), video);
    }

    public async Task AcceptAsync(Guid callId, Guid peerId)
    {
        await EnsureMembersAsync(peerId);
        coordinator.Accept(GetEndpoint(), callId);
    }

    public async Task<CallIceServer[]> GetIceServersAsync(Guid peerId)
    {
        await EnsureMembersAsync(peerId);
        return await iceServers.CreateAsync(userId);
    }

    public async Task SignalAsync(Guid callId, Guid peerId, string payload)
    {
        await EnsureMembersAsync(peerId);
        coordinator.Signal(GetEndpoint(), callId, payload);
    }

    public void End(Guid callId)
    {
        Guid id;
        lock (stateLock) id = endpointId;
        if (id != Guid.Empty) coordinator.End(id, callId);
    }

    public void OnCircuitDown()
    {
        reconnect = IsConnected;
        Disconnect();
        EventReceived?.Invoke(new(Guid.Empty, "disconnected", Guid.Empty));
    }

    public async Task OnCircuitUpAsync()
    {
        if (!reconnect) return;
        reconnect = false;
        await ConnectAsync();
    }

    private async Task EnsureMembersAsync(Guid peerId)
    {
        if (!IsConnected) throw new InvalidOperationException("Calling is disconnected.");
        await using var scope = scopes.CreateAsyncScope();
        var companies = scope.ServiceProvider.GetRequiredService<ICompanyService>();
        var ownCompanies = await companies.GetCompanyIdsForUserAsync(userId);
        var peerCompanies = await companies.GetCompanyIdsForUserAsync(peerId);
        if (ownCompanies.Count != 1 || ownCompanies[0] != companyId ||
            peerCompanies.Count != 1 || peerCompanies[0] != companyId ||
            !await companies.IsMemberAsync(companyId, userId) ||
            !await companies.IsMemberAsync(companyId, peerId))
            throw new UnauthorizedAccessException("Calling is limited to active members of the same company.");
    }

    private void HandleEvent(CallEvent message)
    {
        if (message.Kind == "revoked")
        {
            lock (stateLock)
            {
                connectionGeneration++;
                endpointId = Guid.Empty;
                reconnect = false;
            }
        }
        EventReceived?.Invoke(message);
    }

    private Guid GetEndpoint()
    {
        lock (stateLock)
            return endpointId != Guid.Empty ? endpointId :
                throw new InvalidOperationException("Calling is disconnected.");
    }

    private void Disconnect()
    {
        Guid id;
        lock (stateLock)
        {
            connectionGeneration++;
            id = endpointId;
            endpointId = Guid.Empty;
        }
        if (id == Guid.Empty) return;
        coordinator.Unregister(id);
    }

    public ValueTask DisposeAsync()
    {
        reconnect = false;
        Disconnect();
        return ValueTask.CompletedTask;
    }
}
