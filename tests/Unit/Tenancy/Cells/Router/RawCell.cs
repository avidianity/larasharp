using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>A cell that answers the first requests of each connection, and closes the connection in the middle of the next one.</summary>
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The task of the connection disposes it.")]
internal sealed class RawCell : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly int answers;
    private readonly bool isReset;
    private readonly Task work;
    private int requests;

    internal RawCell(int answers, bool isReset = false)
    {
        this.answers = answers;
        this.isReset = isReset;
        listener.Start();
        work = AcceptAsync();
    }

    internal Uri Address => new($"http://{listener.LocalEndpoint}");

    /// <summary>Gets how many requests arrived, on all connections together.</summary>
    internal int Requests => Volatile.Read(ref requests);

    public async ValueTask DisposeAsync()
    {
        listener.Dispose();
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task AcceptAsync()
    {
        while (true)
            _ = ServeAsync(await listener.AcceptTcpClientAsync().ConfigureAwait(false));
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            for (var served = 0; await reader.ReadLineAsync().ConfigureAwait(false) is not null; served++)
            {
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync().ConfigureAwait(false)))
                {
                }

                Interlocked.Increment(ref requests);
                if (served == answers)
                {
                    // Without time to linger, the system resets the connection instead of closing it.
                    if (isReset)
                        client.LingerState = new LingerOption(enable: true, seconds: 0);
                    return;
                }

                await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nOK"u8.ToArray()).ConfigureAwait(false);
            }
        }
    }
}
