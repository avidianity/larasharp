using System.Globalization;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Feature.Broadcasting;

public sealed class ServeWebSocketCredentialsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("production", "reverb", "", "BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("production", "websocket", "", "BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("production", "log", "", "BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("staging", "reverb", "", "BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("staging", "websocket", "", "BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("staging", "log", "", "BROADCAST_WEBSOCKET_SECRET")]
    [InlineData("production", "reverb", "BROADCAST_WEBSOCKET_SECRET=prod-ws-secret\n", "BROADCAST_WEBSOCKET_KEY")]
    [InlineData("production", "websocket", "BROADCAST_WEBSOCKET_SECRET=prod-ws-secret\n", "BROADCAST_WEBSOCKET_KEY")]
    [InlineData("production", "log", "BROADCAST_WEBSOCKET_SECRET=prod-ws-secret\n", "BROADCAST_WEBSOCKET_KEY")]
    public async Task ServeEnforcesWebSocketCredentialsOutsideLocalAndTestingWhenEndpointIsMapped(
        string environment,
        string connection,
        string extra,
        string expectedSetting)
    {
        using var fixture = new Fixture();
        await WriteNonLocalEnvAsync(fixture.PathName, environment, connection, extra);
        var root = Path.GetDirectoryName(fixture.PathName)!;
        var kernel = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithPackages(Packages.All)
            .WithRouting(api: static web => web.MapBroadcastingWebSockets())
            .CreateConsole(root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        var exitCode = await kernel.RunAsync(["serve", "--urls=http://127.0.0.1:0"], output, error, input: null, timeout.Token);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(expectedSetting, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServeStartsInProductionWithLogConnectionAndNoWebSocketEndpoint()
    {
        using var fixture = new Fixture();
        await WriteNonLocalEnvAsync(fixture.PathName, "production", "log", extra: "DB_CONNECTION=sqlite\nDB_DATABASE=:memory:\n");
        var root = Path.GetDirectoryName(fixture.PathName)!;
        var started = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var kernel = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithPackages(Packages.All)
            .WithRouting(api: web =>
            {
                web.MapControllers();
                web.Lifetime.ApplicationStarted.Register(() =>
                {
                    started = true;
                    timeout.Cancel();
                });
            })
            .CreateConsole(root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);

        var exitCode = await kernel.RunAsync(["serve", "--urls=http://127.0.0.1:0"], output, error, input: null, timeout.Token);

        Assert.True(started, error.ToString());
        Assert.Equal(0, exitCode);
    }

    private static async Task WriteNonLocalEnvAsync(string envPath, string environment, string connection, string extra)
    {
        var content = (await File.ReadAllTextAsync(envPath, Token).ConfigureAwait(false))
            .Replace("APP_ENV=local", $"APP_ENV={environment}", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=strong-db-pass", StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me", "FILESYSTEM_KEY=" + new string('a', 64), StringComparison.Ordinal);
        var driverLines = connection == "reverb"
            ? "REVERB_APP_ID=rv-1\nREVERB_APP_KEY=rv-key\nREVERB_APP_SECRET=rv-secret\nREVERB_HOST=127.0.0.1\n"
            : "";
        FileProtection.WriteOwnerOnly(envPath, $"{content}\nBROADCAST_CONNECTION={connection}\n{driverLines}{extra}", overwrite: true);
    }
}
