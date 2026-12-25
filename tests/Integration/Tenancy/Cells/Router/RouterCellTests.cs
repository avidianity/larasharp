using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.RegularExpressions;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Router;

/// <summary>
/// Sends requests through the router to two real cells. A cell refuses every tenant of another cell,
/// so an answer proves that the router and the application found the same tenant.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RouterCellTests
{
    private const string TryAgain = "503 with Retry-After";

    [DatabaseFact]
    public Task EverySourceReachesTheCellOfItsTenant() => RoutedCells.RunAsync(async (app, cells) =>
    {
        var ofA = await cells.CreateRequestsAsync(cells.First, "aa").ConfigureAwait(false);
        var ofB = await cells.CreateRequestsAsync(cells.Second, "bb").ConfigureAwait(false);
        await cells.BeatAsync().ConfigureAwait(false);
        await WaitForKeysAsync(cells, ofA, ofB).ConfigureAwait(false);

        await AssertAsync(cells, ofA, static request => request.Answer).ConfigureAwait(false);
        await AssertAsync(cells, ofB, static request => request.Answer).ConfigureAwait(false);

        await app.HoldAsync("aa", "cell-b").ConfigureAwait(false);
        await cells.BeatAsync().ConfigureAwait(false);
        await AssertAsync(cells, ofA, static _ => TryAgain).ConfigureAwait(false);
        await AssertAsync(cells, ofB, static request => request.Answer).ConfigureAwait(false);

        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        await cells.BeatAsync().ConfigureAwait(false);
        await AssertAsync(cells, ofA, static request => request.Answer).ConfigureAwait(false);
    });

    /// <summary>Two sources of different tenants never reach a cell, whatever their order is.</summary>
    [DatabaseFact]
    public Task SourcesOfTwoTenantsAreRefused() => RoutedCells.RunAsync(async (_, cells) =>
    {
        var ofA = await cells.CreateRequestsAsync(cells.First, "aa").ConfigureAwait(false);
        var ofB = await cells.CreateRequestsAsync(cells.Second, "bb").ConfigureAwait(false);
        await WaitForKeysAsync(cells, ofA, ofB).ConfigureAwait(false);

        foreach (var one in ofA)
        {
            foreach (var other in ofB.Where(other => other.Headers.Length > 0 && other.Headers[0].Name != one.Headers.FirstOrDefault().Name))
            {
                // Only the header names a tenant on the host of a tenant. The application ignores the other sources there.
                var isRefused = one.Host == RoutedCells.Shared || other.Headers[0].Name == RoutedCells.Header;
                var both = one with { Headers = [.. one.Headers, .. other.Headers] };
                Assert.Equal((both, isRefused ? "400" : one.Answer), (both, await cells.SendAsync(both).ConfigureAwait(false)));
            }
        }
    });

    /// <summary>The router adds no answer that tells more than the application itself does.</summary>
    [DatabaseFact]
    public Task RequestWithoutAKnownTenantGetsTheAnswerOfTheApplication() => RoutedCells.RunAsync(async (_, cells) =>
    {
        RoutedRequest[] requests =
        [
            new("GET", RoutedCells.Shared, "/tenant", string.Empty),
            new("GET", RoutedCells.Shared, "/tenant", string.Empty, (RoutedCells.Header, "nobody")),
            new("GET", RoutedCells.Shared, "/tenant", string.Empty, (RoutedCells.Header, "aa,bb")),
            new("GET", RoutedCells.Shared, "/tenant", string.Empty, ("Origin", "https://nobody.example.com")),
            new("GET", RoutedCells.Shared, "/tenant", string.Empty, ("Authorization", "Bearer a.b.c")),
            new("POST", RoutedCells.Shared, "/webhooks/tk_" + new string('0', 40), string.Empty),
            new("GET", "admin.example.com", "/tenant", string.Empty),
        ];
        foreach (var request in requests)
        {
            var (status, body, response) = await cells.First.SendAsync(request.Method, request.Host, request.Path, request.Headers).ConfigureAwait(false);
            response.Dispose();
            using var routed = await cells.Router.SendAsync(request.Method, request.Host, request.Path, body: null, request.Headers).ConfigureAwait(false);
            Assert.Equal((request, status, WithoutTrace(body)), (request, (int)routed.StatusCode, WithoutTrace(await routed.Content.ReadAsStringAsync(CellApp.Token).ConfigureAwait(false))));
        }

        var unknown = await cells.Router.GetAsync("nobody.example.com", "/tenant").ConfigureAwait(false);
        Assert.Equal((404, "This address is unknown."), unknown);
    });

    [DatabaseFact]
    public Task SocketKeyReachesTheCellOfItsTenant() => RoutedCells.RunAsync(
        async (app, cells) =>
        {
            var keyOfA = await TenantKeyOutput.CreateAsync(app.Workspace, "aa", "websocket").ConfigureAwait(false);
            var keyOfB = await TenantKeyOutput.CreateAsync(app.Workspace, "bb", "websocket").ConfigureAwait(false);
            await CellApp.WaitAsync(() => Task.FromResult(cells.Router.Table.Last is { } map && map.FindByKey(keyOfA) is not null && map.FindByKey(keyOfB) is not null)).ConfigureAwait(false);
            using var first = await OpenAsync(cells, keyOfA).ConfigureAwait(false);
            using var second = await OpenAsync(cells, keyOfB).ConfigureAwait(false);

            await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
            await cells.BeatAsync().ConfigureAwait(false);
            await BroadcastTestHost.ReceiveCloseAsync(first, CellApp.Token).ConfigureAwait(false);
            Assert.Equal(4101, (int)first.CloseStatus!.Value);
            using var again = await OpenAsync(cells, keyOfA).ConfigureAwait(false);
            Assert.Equal(WebSocketState.Open, second.State);
        },
        static (app, _) =>
        {
            foreach (var line in TenantBroadcastServer.Environment.Split('\n'))
                app.Set(line.Split('=', 2)[0], line.Split('=', 2)[1]);
            return TenantBroadcastServer.StartAsync(app.Workspace);
        });

    /// <summary>Connects through the router, and waits until the cell accepted the socket.</summary>
    private static async Task<ClientWebSocket> OpenAsync(RoutedCells cells, string key)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", RoutedCells.Shared);
        await socket.ConnectAsync(BroadcastTestHost.GetServerEndpoints(cells.Router.Web, key).WebSocketUri, CellApp.Token).ConfigureAwait(false);
        BroadcastTestHost.ReadSocketId(await BroadcastTestHost.ReceiveJsonAsync(socket, CellApp.Token).ConfigureAwait(false));
        return socket;
    }

    /// <summary>Real clocks and heartbeats: the client only ever sees an answer of the right tenant, or the request to try again.</summary>
    [DatabaseFact]
    public Task TenantMovesDuringTraffic() => RoutedCells.RunAsync(async (app, cells) =>
    {
        using var end = new CancellationTokenSource();
        var moved = SendUntilAsync(cells, "aa", end.Token);
        var other = SendUntilAsync(cells, "bb", end.Token);
        foreach (var target in (string[])["cell-b", "cell-a"])
        {
            var before = moved.Answers.Count;
            await app.HoldAsync("aa", target).ConfigureAwait(false);
            await CellApp.WaitAsync(() => Task.FromResult(moved.Answers.Skip(before).Contains(TryAgain))).ConfigureAwait(false);
            await app.AssignAsync("aa", target).ConfigureAwait(false);
            await cells.BeatAsync().ConfigureAwait(false);
            before = moved.Answers.Count + 1;
            await CellApp.WaitAsync(() => Task.FromResult(moved.Answers.Count > before + 20)).ConfigureAwait(false);
            Assert.All(moved.Answers.Skip(before), static answer => Assert.Equal("aa:aa", answer));
        }

        await end.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(moved.Work, other.Work).ConfigureAwait(false);
        Assert.Equal(["503 with Retry-After", "aa:aa"], moved.Answers.Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(["bb:bb"], other.Answers.Distinct());
    });

    private static (ConcurrentQueue<string> Answers, Task Work) SendUntilAsync(RoutedCells cells, string code, CancellationToken end)
    {
        var answers = new ConcurrentQueue<string>();
        return (answers, Task.Run(async () =>
        {
            while (!end.IsCancellationRequested)
                answers.Enqueue(await cells.SendAsync(new RoutedRequest("GET", code + ".example.com", "/tenant", string.Empty)).ConfigureAwait(false));
        }, CancellationToken.None));
    }

    /// <summary>A new key changes no revision, so the test waits until the router has read it.</summary>
    private static Task WaitForKeysAsync(RoutedCells cells, params RoutedRequest[][] requests) => CellApp.WaitAsync(() => Task.FromResult(
        requests.All(all => cells.Router.Table.Last!.FindByKey(all.Single(static request => request.Method == "POST").Path.Split('/')[^1]) is not null)));

    private static async Task AssertAsync(RoutedCells cells, RoutedRequest[] requests, Func<RoutedRequest, string> expected)
    {
        foreach (var request in requests)
            Assert.Equal((request, expected(request)), (request, await cells.SendAsync(request).ConfigureAwait(false)));
    }

    private static string WithoutTrace(string body) => Regex.Replace(body, "\"request_id\":\"[^\"]*\"", string.Empty);
}
