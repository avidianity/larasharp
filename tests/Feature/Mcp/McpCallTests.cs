using Larasharp.Tests.McpHost;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Mcp;

[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The client disposes its transport.")]
public sealed class McpCallTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-06-18")]
    public async Task ADisconnectedClientCancelsTheTool(string version)
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var client = await server.ConnectAsync("open", version: version);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var call = client.CallToolAsync("slow", cancellationToken: cancellation.Token).AsTask();
        await server.Journal.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await server.Journal.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    [Fact]
    public async Task ProgressReachesTheClient()
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var client = await server.ConnectAsync("open");
        var updates = new ConcurrentQueue<ProgressNotificationValue>();
        await client.CallToolAsync("import", progress: new Progress<ProgressNotificationValue>(value =>
        {
            updates.Enqueue(value);
            if (updates.Count == 2)
                server.Journal.ProgressSeen.TrySetResult();
        }), cancellationToken: Token);
        Assert.Contains(updates, update => update is { Progress: 1, Total: 2, Message: "Halfway" });
        Assert.Contains(updates, update => update is { Progress: 2, Total: 2, Message: null });
    }

    [Fact]
    public async Task ConcurrentCallsKeepTheirOwnUserAndScope()
    {
        await using var server = await McpHttpServer.StartAsync(http => http.RateLimits["api"] = 1000);
        var callers = await Task.WhenAll(Enumerable.Range(0, 5).Select(async index =>
        {
            await using var client = await server.ConnectAsync("staff", $"sub=user-{index}");
            var calls = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.CallToolAsync("who-am-i", cancellationToken: Token).AsTask()));
            return calls.Select(call => (Expected: $"user-{index}", Actual: Read(call)));
        }));
        var results = callers.SelectMany(calls => calls).ToArray();
        Assert.All(results, result =>
        {
            Assert.Equal(result.Expected, result.Actual.RequestUser);
            Assert.Equal(result.Expected, result.Actual.CurrentUser);
            Assert.Equal(result.Actual.Before, result.Actual.After);
        });
        Assert.Equal(results.Length, results.Select(result => result.Actual.Before).Distinct().Count());
    }

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    public async Task OneClientMayReachSeveralServerInstances(string version)
    {
        await using var first = await McpHttpServer.StartAsync();
        await using var second = await McpHttpServer.StartAsync();
        using var balancer = new AlternatingHandler(first.Http.BaseAddress!, second.Http.BaseAddress!);
        using var http = new HttpClient(balancer);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri("http://balancer.invalid/mcp/open"), TransportMode = HttpTransportMode.StreamableHttp }, http);
        await using var client = await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = version }, cancellationToken: Token);
        for (var call = 0; call < 4; call++)
            Assert.NotEqual(true, (await client.CallToolAsync("ping", cancellationToken: Token)).IsError);
        Assert.All(balancer.Counts, count => Assert.True(count >= 2));
    }

    private static CallerOutput Read(CallToolResult result) => result.StructuredContent!.Value.Deserialize<CallerOutput>(Json)!;
}
