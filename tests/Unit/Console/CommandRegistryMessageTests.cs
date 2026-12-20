using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class CommandRegistryMessageTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("larasharp-cli-lang-");

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void FallsBackToEmbeddedCliMessagesWhenLangFileIsAbsent()
    {
        Assert.NotEmpty(CommandRegistry.Message("list", root.FullName));
        Assert.Throws<KeyNotFoundException>(() => CommandRegistry.Message("nonexistent_key", root.FullName));
    }

    [Fact]
    public async Task PrefersDiskCliMessagesAndFallsBackPerKey()
    {
        var lang = Directory.CreateDirectory(Path.Combine(root.FullName, "lang", "en"));
        await File.WriteAllTextAsync(
            Path.Combine(lang.FullName, "cli.txt"),
            "list Custom list description\n",
            TestContext.Current.CancellationToken);

        Assert.Equal("Custom list description", CommandRegistry.Message("list", root.FullName));
        Assert.NotEmpty(CommandRegistry.Message("help", root.FullName));
    }
}
