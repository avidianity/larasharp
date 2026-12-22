using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class ChannelGeneratorTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("larasharp-channel-gen-");

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public async Task MakeChannelGeneratesTypedBroadcastChannelAndModule()
    {
        var registry = CommandRegistry.Create(root.FullName);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await registry.RunAsync(["make:channel", "Orders", "OrderUpdates"], output, error);
        Assert.Equal(0, exitCode);
        Assert.Equal("", error.ToString());

        var channelPath = Path.Combine(root.FullName, "app", "Modules", "Orders", "Channels", "OrderUpdatesChannel.cs");
        var modulePath = Path.Combine(root.FullName, "app", "Modules", "Orders", "OrdersModule.cs");
        Assert.True(File.Exists(channelPath));
        Assert.True(File.Exists(modulePath));

        var content = await File.ReadAllTextAsync(channelPath, TestContext.Current.CancellationToken);
        Assert.Contains("namespace Larasharp.App.Modules.Orders.Channels;", content, StringComparison.Ordinal);
        Assert.Contains("internal sealed class OrderUpdatesChannel : IBroadcastChannel", content, StringComparison.Ordinal);
        Assert.Contains("JoinAsync(", content, StringComparison.Ordinal);
        Assert.NotEmpty(CommandRegistry.Message("make:channel", root.FullName));
    }
}
