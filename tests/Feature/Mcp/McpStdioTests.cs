using Larasharp.Tests.McpHost;
using Larasharp.Tests.Support.Core;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Mcp;

[SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Tests have no synchronization context.")]
public sealed class McpStdioTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    public async Task ToolsWorkOverStdio(string version)
    {
        using var workspace = McpHttpServer.Workspace();
        await using var client = await McpClient.CreateAsync(
            Transport(workspace, "open"), Options(version), cancellationToken: Token);
        Assert.Equal(version, client.NegotiatedProtocolVersion);
        var found = await client.CallToolAsync("find-order", McpProtocolTests.Arguments("A-7"), cancellationToken: Token);
        Assert.Equal("A-7", found.StructuredContent!.Value.GetProperty("order_number").GetString());
        var failed = await client.CallToolAsync("broken", McpProtocolTests.Arguments("A-7"), cancellationToken: Token);
        Assert.True(failed.IsError);
        Assert.DoesNotContain(BrokenTool.Secret, Assert.IsType<TextContentBlock>(Assert.Single(failed.Content)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLocalUserIsAuthorizedAndEachCallHasItsOwnScope()
    {
        using var workspace = McpHttpServer.Workspace();
        await using var client = await McpClient.CreateAsync(Transport(workspace, "staff"), Options(), cancellationToken: Token);
        Assert.Equal(["cancel-order", "who-am-i"], (await client.ListToolsAsync(cancellationToken: Token)).Select(tool => tool.Name));
        var calls = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.CallToolAsync("who-am-i", cancellationToken: Token).AsTask()));
        Assert.All(calls, call => Assert.Equal("local", call.StructuredContent!.Value.GetProperty("current_user").GetString()));
        Assert.Equal(4, calls.Select(call => call.StructuredContent!.Value.GetProperty("before").GetGuid()).Distinct().Count());
    }

    [Fact]
    public async Task OnlyProtocolMessagesReachStandardOutputAndClosingInputStopsTheServer()
    {
        using var workspace = McpHttpServer.Workspace();
        await File.AppendAllTextAsync(workspace.PathOf(".env"), "\nLOG_CHANNEL=stdout\nLOG_LEVEL=debug\n", Token);
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Host, "mcp:serve", "open" },
            WorkingDirectory = workspace.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        try
        {
            var error = process.StandardError.ReadToEndAsync(Token);
            await process.StandardInput.WriteLineAsync(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}"""
                    .AsMemory(), Token);
            var lines = new List<string?> { await process.StandardOutput.ReadLineAsync(Token) };
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""".AsMemory(), Token);
            await process.StandardInput.WriteLineAsync(
                McpHttpServer.Message("tools/call", """{"name":"broken","arguments":{"order_number":"A-PRIVATE"}}""").AsMemory(), Token);
            lines.Add(await process.StandardOutput.ReadLineAsync(Token));
            process.StandardInput.Close();
            lines.AddRange((await process.StandardOutput.ReadToEndAsync(Token)).Split('\n', StringSplitOptions.RemoveEmptyEntries));
            await process.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(20), Token);

            Assert.Equal(0, process.ExitCode);
            Assert.All(lines, line => Assert.Equal("2.0", JsonElement.Parse(line!).GetProperty("jsonrpc").GetString()));
            var logged = await error;
            Assert.Contains(BrokenTool.Secret, logged, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE", logged, StringComparison.Ordinal);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    [Theory]
    [InlineData("missing", "missing")]
    [InlineData(null, "3 registered MCP servers")]
    public async Task ServeNeedsAKnownServer(string? name, string expected)
    {
        using var workspace = McpHttpServer.Workspace();
        var errors = new ConcurrentQueue<string>();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await McpClient.CreateAsync(Transport(workspace, name, errors.Enqueue), Options(), cancellationToken: Token));
        Assert.Contains(expected, string.Join('\n', errors), StringComparison.Ordinal);
    }

    private static string Host => typeof(McpHostApplication).Assembly.Location;

    /// <summary>A busy machine can need more than the default five seconds for the first answer. The initialization timeout still applies.</summary>
    private static McpClientOptions Options(string? version = null) => new() { ProtocolVersion = version, DiscoverProbeTimeout = Timeout.InfiniteTimeSpan };

    private static StdioClientTransport Transport(TempWorkspace workspace, string? server, Action<string>? errors = null) => new(new StdioClientTransportOptions
    {
        Command = "dotnet",
        Arguments = server is null ? [Host, "mcp:serve"] : [Host, "mcp:serve", server],
        WorkingDirectory = workspace.Root,
        StandardErrorLines = errors,
    });
}
