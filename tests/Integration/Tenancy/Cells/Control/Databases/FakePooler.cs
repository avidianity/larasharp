using Larasharp.Framework.Database.Contracts;
using System.Net;
using System.Net.Sockets;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>Stands before a server and gives the client a process ID of its own, as a connection pooler does.</summary>
internal sealed class FakePooler : IAsyncDisposable
{
    /// <summary>The start of the message with the process ID, which follows it.</summary>
    private static readonly byte[] KeyMessage = [(byte)'K', 0, 0, 0, 12];

    private readonly CancellationTokenSource stop = new();
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly DatabaseConnectionOptions server;
    private readonly Task work;

    internal FakePooler(DatabaseConnectionOptions server)
    {
        this.server = server;
        listener.Start();
        work = AcceptAsync();
    }

    internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(false);
        listener.Dispose();
        stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        List<Task> clients = [];
        try
        {
            while (true)
                clients.Add(ServeAsync(await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false)));
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAll(clients).ConfigureAwait(false);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var near = client;
        using var far = new TcpClient();
        try
        {
            await far.ConnectAsync(server.Host, server.Port, stop.Token).ConfigureAwait(false);
            await Task.WhenAny(PumpAsync(near, far, static _ => { }), PumpAsync(far, near, ChangeProcess)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException)
        {
            // One side is gone, so the other one goes too.
        }
    }

    private async Task PumpAsync(TcpClient from, TcpClient to, Action<Memory<byte>> change)
    {
        var buffer = new byte[65536];
        while (await from.GetStream().ReadAsync(buffer, stop.Token).ConfigureAwait(false) is > 0 and var count)
        {
            change(buffer.AsMemory(0, count));
            await to.GetStream().WriteAsync(buffer.AsMemory(0, count), stop.Token).ConfigureAwait(false);
        }
    }

    private static void ChangeProcess(Memory<byte> answer)
    {
        var start = answer.Span.IndexOf(KeyMessage);
        if (start >= 0)
            answer.Span[start + KeyMessage.Length + 3] ^= 1;
    }
}
