using Larasharp.Framework.Configuration;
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
}
