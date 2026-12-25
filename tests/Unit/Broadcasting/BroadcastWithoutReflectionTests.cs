using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Runs the authorization endpoint and the Redis backplane normally, and again in a process without reflection-based JSON.</summary>
public sealed class BroadcastWithoutReflectionTests
{
    private const string ChildVariable = "LARASHARP_TEST_WITHOUT_REFLECTION";
    private static readonly bool IsChild = Environment.GetEnvironmentVariable(ChildVariable) == "1";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProcessWithoutReflectionPassesTheOtherTests()
    {
        if (IsChild)
        {
            Assert.False(JsonSerializer.IsReflectionEnabledByDefault);
            return;
        }

        Assert.True(JsonSerializer.IsReflectionEnabledByDefault);
        var assembly = typeof(BroadcastWithoutReflectionTests).Assembly.Location;
        var folder = Directory.CreateTempSubdirectory("without-reflection-");
        try
        {
            var settings = JsonNode.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(assembly, ".runtimeconfig.json"), Token))!;
            settings["runtimeOptions"]!["configProperties"]!["System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault"] = false;
            var config = Path.Combine(folder.FullName, "tests.runtimeconfig.json");
            await File.WriteAllTextAsync(config, settings.ToJsonString(), Token);

            var (exit, output) = await RunAsync(["exec", "--runtimeconfig", config, assembly, "-class", typeof(BroadcastWithoutReflectionTests).FullName!]);

            Assert.True(exit == 0 && output.Contains("Total: 3, Errors: 0, Failed: 0, Skipped: 0", StringComparison.Ordinal), output);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AuthorizationEndpointAnswersEveryKindOfChannel()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(
            fixture.PathName,
            $"\nBROADCAST_CONNECTION=websocket\nBROADCAST_WEBSOCKET_KEY=key\nBROADCAST_WEBSOCKET_SECRET=secret\nBROADCAST_ENCRYPTION_MASTER_KEY={Convert.ToBase64String(new byte[32])}\n",
            Token);
        await using var app = BroadcastTestHost.BuildWebSocketHost(ApplicationOptions.Load(fixture.PathName), BroadcastTestHost.RegisterChatChannel);
        await app.StartAsync(Token);
        using var http = new HttpClient { BaseAddress = BroadcastTestHost.GetServerEndpoints(app, "key").BaseAddress };

        Assert.Equal(["auth"], await AuthorizeAsync(http, "private-chat.1"));
        Assert.Equal(["auth", "shared_secret"], await AuthorizeAsync(http, "private-encrypted-chat.1"));
        Assert.Equal(["auth", "channel_data"], await AuthorizeAsync(http, "presence-chat.1"));
    }

    [Fact]
    public async Task BackplaneMessageKeepsEveryValue()
    {
        var backplane = new RedisBroadcastBackplane(new FakeRedisConnection());
        var sent = new BroadcastBackplaneMessage("node", ["orders", "private-x"], "saved", """{"id":1}""", "1.2") { UserId = "7" };
        BroadcastBackplaneMessage? received = null;
        var subscription = await backplane.SubscribeAsync(
            message =>
            {
                received = message;
                return Task.CompletedTask;
            },
            Token);
        await using var lifetime = subscription.ConfigureAwait(true);

        await backplane.PublishAsync(sent, Token);

        Assert.NotNull(received);
        Assert.Equal(sent.Channels, received.Channels);
        Assert.Equal(sent, received with { Channels = sent.Channels });
    }

    private static async Task<string[]> AuthorizeAsync(HttpClient http, string channel)
    {
        using var form = new FormUrlEncodedContent([new("channel_name", channel), new("socket_id", "1.2")]);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth") { Content = form };
        request.Headers.Add("X-Test-User", "7");
        using var response = await http.SendAsync(request, Token).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = JsonElement.Parse(await response.Content.ReadAsStringAsync(Token).ConfigureAwait(true));
        return [.. answer.EnumerateObject().Select(static property => property.Name)];
    }

    private static async Task<(int Exit, string Output)> RunAsync(string[] arguments)
    {
        using var process = System.Diagnostics.Process.Start(new ProcessStartInfo("dotnet", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { [ChildVariable] = "1" },
        })!;
        var output = process.StandardOutput.ReadToEndAsync(Token);
        var error = process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token).ConfigureAwait(true);
        return (process.ExitCode, await output.ConfigureAwait(true) + await error.ConfigureAwait(true));
    }
}
