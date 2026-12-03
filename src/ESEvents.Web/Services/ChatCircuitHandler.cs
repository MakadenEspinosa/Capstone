using Microsoft.AspNetCore.Components.Server.Circuits;

namespace ESEvents.Web.Services;

public sealed class ChatCircuitHandler(
    ISignalRService signalRService,
    ILogger<ChatCircuitHandler> logger) : CircuitHandler
{
    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken) =>
        signalRService.OnCircuitConnectionDownAsync();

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
    }
}
