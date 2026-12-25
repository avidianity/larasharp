using Larasharp.Tests.Support.Tenancy;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Feature.Mcp;

/// <summary>Uses an MCP server through the router for cells.</summary>
[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The client disposes its transport.")]
public sealed class McpRouterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The tool waits until the client saw the first progress, so a router that collects the answer never ends.</summary>
    [Fact]
    public async Task ProgressAndResultPassTheRouter()
    {
        await using var server = await McpHttpServer.StartAsync();
        await using var router = await RouterApp.ServeAsync(server.Http.BaseAddress!);
        await using var client = await ConnectAsync(router);
        var updates = new ConcurrentQueue<ProgressNotificationValue>();

        var result = await client.CallToolAsync("import", progress: new Progress<ProgressNotificationValue>(value =>
        {
            updates.Enqueue(value);
            if (updates.Count == 2)
                server.Journal.ProgressSeen.TrySetResult();
        }), cancellationToken: Token);

        Assert.NotEqual(true, result.IsError);
        Assert.Contains(updates, static update => update is { Progress: 1, Total: 2, Message: "Halfway" });
    }

    private static Task<McpClient> ConnectAsync(RouterApp router) => McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(router.Address, "/mcp/open"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Host"] = "aa.example.com" },
        }),
        cancellationToken: Token);
}
