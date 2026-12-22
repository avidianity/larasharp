using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Feature.Console;

public sealed class ConsoleKernelTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("kernel ");

    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task ListsAllCommandGroupsAndShowsHelpBeforeSetup()
    {
        var kernel = Application.Configure().CreateConsole(root.FullName);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync([], output, error));
        var list = output.ToString();
        foreach (var name in new[] { "make:command", "queue:work", "contract:generate", "contract:check", "serve" })
            Assert.Contains(name, list, StringComparison.Ordinal);
        Assert.Equal(0, await kernel.RunAsync(["serve", "--help"], output, error));
        Assert.Contains("serve {--urls=}", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
        Assert.Empty(root.GetFileSystemInfos());
    }

    [Fact]
    public async Task PublishedHostOnlyListsRuntimeCommands()
    {
        var kernel = Application.Configure().CreateConsole(root.FullName, source: false);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["list"], output, TextWriter.Null));
        var list = output.ToString();
        foreach (var name in new[] { "make:", "env:init", "contract:generate" })
            Assert.DoesNotContain(name, list, StringComparison.Ordinal);
        Assert.Contains("contract:check", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitializesEnvironmentBeforeRunningScopedCommands()
    {
        var source = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(source, ".env.example"), Path.Combine(root.FullName, ".env.example"));
        var kernel = Application.Configure().CreateConsole(root.FullName);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await kernel.RunAsync(["cache:clear"], TextWriter.Null, error));
        Assert.NotEmpty(error.ToString());
        Assert.Equal(0, await kernel.RunAsync(["env:init"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(0, await kernel.RunAsync(["cache:clear"], TextWriter.Null, TextWriter.Null));
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["cache:prune"], output, TextWriter.Null));
        Assert.Contains("0 expired cache entries deleted.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContractCommandsResolveFilesRelativeToTheProject()
    {
        var kernel = Application.Configure().CreateConsole(root.FullName);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["contract:generate", "api.json"], TextWriter.Null, error));
        Assert.True(File.Exists(Path.Combine(root.FullName, "api.json")));
        Assert.Equal(0, await kernel.RunAsync(["contract:check", "--snapshot=api.json", "--released=api.json"], TextWriter.Null, error));
        Assert.Empty(error.ToString());
        Assert.Equal(1, await kernel.RunAsync(["contract:check"], TextWriter.Null, error));
        Assert.NotEmpty(error.ToString());
    }

    [Theory]
    [InlineData("contract:generate", "")]
    [InlineData("contract:generate", "   ")]
    [InlineData("contract:check", "--snapshot=")]
    [InlineData("contract:check", "--snapshot=   ")]
    [InlineData("contract:check", "--released=")]
    [InlineData("contract:check", "--released=   ")]
    public async Task ContractCommandsRejectEmptyOrWhitespacePaths(string command, string argument)
    {
        var kernel = Application.Configure().CreateConsole(root.FullName);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await kernel.RunAsync([command, argument], output, error));
        Assert.Empty(output.ToString());
        Assert.Contains("Path must not be empty.", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(root.GetFileSystemInfos());
    }
}
