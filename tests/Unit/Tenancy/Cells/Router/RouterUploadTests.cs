using Larasharp.Tests.Support.Tenancy;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>Only the cell decides how slowly a client may send a body.</summary>
public sealed class RouterUploadTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The pause is longer than the 5 seconds that a server usually allows.</summary>
    [Fact]
    public Task SlowUploadArrivesWhenTheCellAllowsIt() => RunAsync(12, bodyRate: null, static async (stream, reader) =>
    {
        await Task.Delay(TimeSpan.FromSeconds(7.5), Token).ConfigureAwait(true);
        await stream.WriteAsync("second"u8.ToArray(), Token).ConfigureAwait(true);

        Assert.Contains("\r\n12\r\n", await reader.ReadToEndAsync(Token).ConfigureAwait(true), StringComparison.Ordinal);
    });

    /// <summary>A client that sends a little now and then holds the router for no longer than the cell allows.</summary>
    [Fact]
    public Task CellEndsAnUploadThatIsTooSlow() => RunAsync(10_000, new MinDataRate(240, TimeSpan.FromSeconds(1.5)), static async (stream, reader) =>
    {
        var status = reader.ReadLineAsync(Token).AsTask();
        for (var count = 0; count < 60 && !status.IsCompleted; count++)
        {
            await stream.WriteAsync("x"u8.ToArray(), Token).ConfigureAwait(true);
            await Task.WhenAny(status, Task.Delay(500, Token)).ConfigureAwait(true);
        }

        Assert.True(status.IsCompleted);
        // The answer of the cell is lost when the cell closes its connection before the router has read it.
        Assert.Matches("^HTTP/1.1 (408|502) ", await status.ConfigureAwait(true));
    });

    /// <summary>Sends the start of a body, and gives the test the connection and what comes back.</summary>
    private static async Task RunAsync(int length, MinDataRate? bodyRate, Func<NetworkStream, StreamReader, Task> test)
    {
        var cell = await TestCell.StartAsync(
            static async context =>
            {
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
                await context.Response.WriteAsync(body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).ConfigureAwait(false);
            },
            bodyRate).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(cell.Address).ConfigureAwait(true);
        await using var routerLifetime = router.ConfigureAwait(true);
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", router.Address.Port, Token).ConfigureAwait(true);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"POST /upload HTTP/1.1\r\nHost: aa.example.com\r\nContent-Length: {length}\r\nConnection: close\r\n\r\nfirst "), Token).ConfigureAwait(true);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await test(stream, reader).ConfigureAwait(true);
    }
}
