using Npgsql;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>
/// Passes connections on to a server, and can make the open ones hang, as a lost network does.
/// Nobody tells the client, so only a time limit can find such a connection.
/// </summary>
internal sealed class StallingProxy : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stopped = new();
    private readonly ConcurrentBag<CancellationTokenSource> open = [];
    private readonly ConcurrentBag<Task> work = [];
    private readonly string host;
    private readonly int port;
    private volatile TaskCompletionSource? pause;

    private volatile bool replies;

    internal void PauseReplies()
    {
        replies = true;
        Pause();
    }

    internal void Pause() => pause = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void Resume() => pause?.TrySetResult();

    private async Task SendAsync(NetworkStream source, NetworkStream destination, bool response, CancellationToken token)
    {
        var buffer = new byte[16384];
        while (await source.ReadAsync(buffer, token).ConfigureAwait(false) is var size && size > 0)
        {
            if (pause is { } gate && response == replies)
                await gate.Task.WaitAsync(token).ConfigureAwait(false);
            await destination.WriteAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
        }
    }

    private long delay;
    private volatile bool isRefusing;

    internal StallingProxy(string host, int port)
    {
        (this.host, this.port) = (host, port);
        listener.Start();
        work.Add(AcceptAsync());
    }

    /// <summary>Starts a proxy for the central database, and lets every process that starts after this use it.</summary>
    internal static StallingProxy For(CellApp app)
    {
        var server = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        var proxy = new StallingProxy(server.Host!, server.Port);
        app.Set("DB_HOST", "127.0.0.1");
        app.Set("DB_PORT", proxy.Port.ToString(CultureInfo.InvariantCulture));
        return proxy;
    }

    internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Passes nothing more on for the connections that are open now. New connections work.</summary>
    internal async Task StallAsync()
    {
        while (open.TryTake(out var connection))
            await connection.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>Makes only the next connection wait before it works, as on a busy machine.</summary>
    internal void DelayNext(TimeSpan time) => Interlocked.Exchange(ref delay, time.Ticks);

    /// <summary>Closes every new connection at once, or lets them work again.</summary>
    internal void Refuse(bool isRefusing) => this.isRefusing = isRefusing;

    public async ValueTask DisposeAsync()
    {
        Resume();
        await stopped.CancelAsync().ConfigureAwait(false);
        listener.Dispose();
        await Task.WhenAll(work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stopped.Dispose();
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The task of the connection disposes them.")]
    private async Task AcceptAsync()
    {
        while (!stopped.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(stopped.Token).ConfigureAwait(false);
            var stall = new CancellationTokenSource();
            open.Add(stall);
            work.Add(PassAsync(client, stall));
        }
    }

    private async Task PassAsync(TcpClient client, CancellationTokenSource stall)
    {
        using var server = new TcpClient();
        using (client)
        using (stall)
        {
            if (isRefusing)
                return;
            await Task.Delay(TimeSpan.FromTicks(Interlocked.Exchange(ref delay, 0)), stopped.Token).ConfigureAwait(false);
            await server.ConnectAsync(host, port, stopped.Token).ConfigureAwait(false);
            var (near, far) = (client.GetStream(), server.GetStream());
            await Task.WhenAny(SendAsync(near, far, false, stall.Token), SendAsync(far, near, true, stall.Token)).ConfigureAwait(false);
            // A stalled connection stays open without an answer until the proxy ends.
            if (stall.IsCancellationRequested)
                await Task.Delay(Timeout.Infinite, stopped.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
