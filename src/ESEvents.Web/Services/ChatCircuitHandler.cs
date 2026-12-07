using Microsoft.AspNetCore.Components.Server.Circuits;

namespace ESEvents.Web.Services;

public sealed class ChatCircuitHandler(
    ISignalRService signalRService,
    CallService calls,
    ILogger<ChatCircuitHandler> logger) : CircuitHandler
{
    public override async Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        calls.OnCircuitDown();
        await signalRService.OnCircuitConnectionDownAsync();
    }

    public override async Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        try
        {
            await signalRService.OnCircuitConnectionUpAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not restore the chat connection after the circuit reconnected.");
        }
        try
        {
            await calls.OnCircuitUpAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not restore calling after the circuit reconnected.");
        }
    }
}
