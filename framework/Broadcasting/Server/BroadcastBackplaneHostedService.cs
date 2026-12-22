namespace Larasharp.Framework.Broadcasting.Server;

internal sealed class BroadcastBackplaneHostedService(BroadcastWebSocketHub hub) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => hub.DisposeAsync().AsTask();
}
