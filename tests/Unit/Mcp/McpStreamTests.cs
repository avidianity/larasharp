using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Server;
using Larasharp.Framework.Mcp.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
public sealed class McpStreamTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AServerAnswersOverStreamsUntilTheInputEnds()
    {
        await using var app = McpTestHost.Build();
        var requests = new Pipe();
        var responses = new Pipe();
        var server = McpStdioServer.RunAsync(
            McpServerRegistry.From(app.Services).Get("staff"), app.Services, requests.Reader.AsStream(), responses.Writer.AsStream(), Token);
        await using (var client = await McpClient.CreateAsync(
            new StreamClientTransport(requests.Writer.AsStream(), responses.Reader.AsStream()), cancellationToken: Token))
        {
            Assert.Equal(["cancel-order", "who-am-i"], (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.Name));
            var caller = await client.CallToolAsync("who-am-i", cancellationToken: Token);
            Assert.Equal("local", caller.StructuredContent!.Value.GetProperty("current_user").GetString());
        }

        await requests.Writer.CompleteAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    [Fact]
    public async Task CallsAreTracedWithoutTheirArguments()
    {
        await using var app = McpTestHost.Build();
        using var parent = new Activity("test");
        parent.Start();
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == McpTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == parent.TraceId)
                    stopped.Add(activity);
            },
        };
        ActivitySource.AddActivityListener(listener);
        await app.Services.Mcp("open").CallToolAsync("find-order", """{"order_number":"PRIVATE"}""", Token);

        var activity = Assert.Single(stopped);
        Assert.Equal("mcp.tools/call", activity.OperationName);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal("find-order", activity.GetTagItem("mcp.primitive"));
        Assert.Equal("failed", activity.GetTagItem("mcp.outcome"));
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Value?.ToString()?.Contains("PRIVATE", StringComparison.Ordinal) == true);
    }
}
