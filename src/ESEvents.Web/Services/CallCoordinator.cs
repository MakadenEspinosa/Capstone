namespace ESEvents.Web.Services;

public sealed record CallEvent(Guid CallId, string Kind, Guid PeerId, string? PeerName = null,
    bool Video = false, string? Payload = null);

/// <summary>Coordinates calls between interactive circuits on a single application instance.</summary>
public sealed class CallCoordinator(ILogger<CallCoordinator> logger)
{
    private sealed record Endpoint(Guid Id, Guid UserId, Guid CompanyId, Action<CallEvent> Notify);
    private sealed class Call(Guid id, Endpoint caller, Guid calleeId, bool video)
    {
        public Guid Id { get; } = id;
        public Endpoint Caller { get; } = caller;
        public Guid CalleeId { get; } = calleeId;
        public bool Video { get; } = video;
        public Endpoint? Callee { get; set; }
    }

    private readonly object gate = new();
    private readonly Dictionary<Guid, Endpoint> endpoints = [];
    private readonly Dictionary<Guid, Call> calls = [];

    public Guid Register(Guid userId, Guid companyId, Action<CallEvent> notify)
    {
        var endpoint = new Endpoint(Guid.NewGuid(), userId, companyId, notify);
        lock (gate) endpoints.Add(endpoint.Id, endpoint);
        return endpoint.Id;
    }

    public void Start(Guid endpointId, Guid callId, Guid recipientId, string callerName, bool video)
    {
        Call call;
        lock (gate)
        {
            var caller = GetEndpoint(endpointId);
            if (caller.UserId == recipientId) throw new InvalidOperationException("You cannot call yourself.");
            if (calls.Values.Any(c => c.Caller.UserId == caller.UserId || c.CalleeId == caller.UserId ||
                                      c.Caller.UserId == recipientId || c.CalleeId == recipientId))
                throw new InvalidOperationException("One of you is already in a call.");
            var recipients = endpoints.Values.Where(e => e.CompanyId == caller.CompanyId && e.UserId == recipientId).ToList();
            if (recipients.Count == 0) throw new InvalidOperationException("This person is not available for a call.");
            call = new Call(callId, caller, recipientId, video);
            calls.Add(call.Id, call);
            Notify(recipients, new(call.Id, "incoming", call.Caller.UserId, callerName, video));
        }
        _ = ExpireAsync(call.Id);
    }

    public void Accept(Guid endpointId, Guid callId)
    {
        Endpoint caller;
        List<Endpoint> otherDevices;
        Call call;
        lock (gate)
        {
            var endpoint = GetEndpoint(endpointId);
            call = GetCall(callId);
            if (call.CalleeId != endpoint.UserId || call.Caller.CompanyId != endpoint.CompanyId || call.Callee is not null)
                throw new InvalidOperationException("This call is no longer available.");
            call.Callee = endpoint;
            caller = call.Caller;
            otherDevices = endpoints.Values.Where(e => e.UserId == endpoint.UserId &&
                e.CompanyId == endpoint.CompanyId && e.Id != endpoint.Id).ToList();
        }
        Notify(otherDevices, new(callId, "dismissed", caller.UserId));
        Notify([caller], new(callId, "accepted", call.CalleeId, Video: call.Video));
    }

    public void Signal(Guid endpointId, Guid callId, string payload)
    {
        if (string.IsNullOrEmpty(payload) || payload.Length > 32768)
            throw new ArgumentException("Invalid call signaling data.", nameof(payload));
        Endpoint target;
        Guid sender;
        lock (gate)
        {
            var endpoint = GetEndpoint(endpointId);
            var call = GetCall(callId);
            if (call.Callee is null) throw new InvalidOperationException("The call has not been accepted.");
            target = endpoint.Id == call.Caller.Id ? call.Callee :
                endpoint.Id == call.Callee.Id ? call.Caller :
                throw new UnauthorizedAccessException("You are not a participant in this call.");
            sender = endpoint.UserId;
        }
        Notify([target], new(callId, "signal", sender, Payload: payload));
    }

    public void End(Guid endpointId, Guid callId)
    {
        List<Endpoint> targets;
        Guid userId;
        lock (gate)
        {
            var endpoint = GetEndpoint(endpointId);
            var call = GetCall(callId);
            if (endpoint.Id != call.Caller.Id && endpoint.Id != call.Callee?.Id &&
                !(call.Callee is null && endpoint.UserId == call.CalleeId && endpoint.CompanyId == call.Caller.CompanyId))
                throw new UnauthorizedAccessException("You are not a participant in this call.");
            userId = endpoint.UserId;
            targets = RemoveCall(call);
        }
        Notify(targets, new(callId, "ended", userId));
    }

    public void Unregister(Guid endpointId)
    {
        List<(Guid Id, List<Endpoint> Targets)> ended = [];
        lock (gate)
        {
            if (!endpoints.Remove(endpointId, out var endpoint)) return;
            foreach (var call in calls.Values.Where(c => c.Caller.Id == endpointId || c.Callee?.Id == endpointId ||
                         (c.Callee is null && c.CalleeId == endpoint.UserId && c.Caller.CompanyId == endpoint.CompanyId &&
                          !endpoints.Values.Any(e => e.UserId == endpoint.UserId && e.CompanyId == endpoint.CompanyId))).ToList())
                ended.Add((call.Id, RemoveCall(call)));
        }
        foreach (var (id, targets) in ended) Notify(targets, new(id, "ended", Guid.Empty));
    }

    public void Revoke(Guid companyId, Guid userId)
    {
        Endpoint[] matches;
        lock (gate)
            matches = endpoints.Values.Where(e => e.CompanyId == companyId && e.UserId == userId).ToArray();
        foreach (var endpoint in matches)
        {
            Unregister(endpoint.Id);
            Notify([endpoint], new(Guid.Empty, "revoked", Guid.Empty));
        }
    }

    private List<Endpoint> RemoveCall(Call call)
    {
        calls.Remove(call.Id);
        return endpoints.Values.Where(e => e.Id == call.Caller.Id ||
            (e.CompanyId == call.Caller.CompanyId && e.UserId == call.CalleeId)).ToList();
    }

    private async Task ExpireAsync(Guid callId)
    {
        await Task.Delay(TimeSpan.FromSeconds(45));
        List<Endpoint>? targets = null;
        lock (gate)
            if (calls.TryGetValue(callId, out var call) && call.Callee is null) targets = RemoveCall(call);
        if (targets is not null) Notify(targets, new(callId, "ended", Guid.Empty));
    }

    private Endpoint GetEndpoint(Guid id) =>
        endpoints.TryGetValue(id, out var endpoint) ? endpoint : throw new InvalidOperationException("Calling is disconnected.");

    private Call GetCall(Guid id) =>
        calls.TryGetValue(id, out var call) ? call : throw new InvalidOperationException("This call has ended.");

    private void Notify(IEnumerable<Endpoint> targets, CallEvent message)
    {
        foreach (var endpoint in targets)
        {
            try { endpoint.Notify(message); }
            catch (Exception exception) { logger.LogWarning(exception, "Call notification failed for endpoint {EndpointId}", endpoint.Id); }
        }
    }
}
