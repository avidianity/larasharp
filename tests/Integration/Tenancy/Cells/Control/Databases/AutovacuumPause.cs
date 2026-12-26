namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>Stops autovacuum on a server for one test, because it drops the temporary tables that a crash left behind.</summary>
internal sealed class AutovacuumPause : IAsyncDisposable
{
    private readonly CopyServer server;

    private AutovacuumPause(CopyServer server) => this.server = server;

    internal static async Task<AutovacuumPause> StartAsync(CopyServer server)
    {
        var pause = new AutovacuumPause(server);
        await pause.SetAsync("set autovacuum = off").ConfigureAwait(false);
        return pause;
    }

    public async ValueTask DisposeAsync() => await SetAsync("reset autovacuum").ConfigureAwait(false);

    private async Task SetAsync(string change)
    {
        await server.RunAsync("postgres", $"alter system {change}").ConfigureAwait(false);
        await server.RunAsync("postgres", "select pg_reload_conf()::text").ConfigureAwait(false);
    }
}
