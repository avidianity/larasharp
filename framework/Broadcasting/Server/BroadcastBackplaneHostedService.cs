namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastBackplaneHostedService(BroadcastWebSocketHub hub) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => hub.StartBackplaneAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => hub.DisposeAsync().AsTask();
}
