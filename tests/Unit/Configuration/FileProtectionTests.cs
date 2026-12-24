using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class FileProtectionTests
{
    [Fact]
    public async Task FailedWriteLeavesNoTemporaryFile()
    {
        using var workspace = new TempWorkspace("protect-");
        var target = workspace.PathOf("settings");
        Directory.CreateDirectory(Path.Combine(target, "child"));
        var error = Record.Exception(() => FileProtection.WriteOwnerOnly(target, "secret", overwrite: true));
        Assert.True(error is IOException or UnauthorizedAccessException, "Windows reports a directory in the way as denied access.");
        Assert.Equal([target], Directory.GetFileSystemEntries(workspace.Root));

        var file = workspace.PathOf(".env");
        FileProtection.WriteOwnerOnly(file, "first");
        FileProtection.WriteOwnerOnly(file, "second", overwrite: true);
        Assert.Equal("second", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFileSystemEntries(workspace.Root).Length);
    }

    [Fact]
    public async Task CommandSaysHowToProtectACopiedEnvironmentFile()
    {
        using var workspace = new TempWorkspace("protect-");
        workspace.WriteOwnerOnly("source.env", "APP_NAME=Copied\nAPP_ENV=local\n");
        await File.WriteAllTextAsync(
            workspace.PathOf(".env"),
            await File.ReadAllTextAsync(workspace.PathOf("source.env"), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

        var writer = new StringWriter();
        await using var lifetime = writer.ConfigureAwait(true);
        var console = ApplicationDefinition.Create(typeof(FileProtection).Assembly).CreateConsole(workspace.Root);
        var exitCode = await console.RunAsync(["migrate"], writer, writer, input: null, TestContext.Current.CancellationToken);
        var output = writer.ToString();

        Assert.NotEqual(CommandExitCodes.Success, exitCode);
        Assert.Contains("Only its owner may access the configuration file '.env'.", output, StringComparison.Ordinal);
        Assert.Contains(OperatingSystem.IsWindows() ? "icacls .env" : "chmod 600 .env", output, StringComparison.Ordinal);
        Assert.DoesNotContain(workspace.Root, output, StringComparison.Ordinal);
    }
}
