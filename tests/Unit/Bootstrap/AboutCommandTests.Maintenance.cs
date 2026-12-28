using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

public sealed partial class AboutCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportsLeaveSqliteDirectoryEmpty(bool readOnly)
    {
        if (readOnly && OperatingSystem.IsWindows())
            return;
        var directory = workspace.CreateSubdirectory("database");
        WriteEnv(("DB_CONNECTION", "sqlite"), ("DB_DATABASE", Path.Combine(directory.FullName, "empty.sqlite")),
            ("CACHE_STORE", "database"), ("MAINTENANCE_DRIVER", "cache"));
        var probe = new StartProbe(static _ => { });
        var original = directory.UnixFileMode;
        try
        {
            if (!OperatingSystem.IsWindows() && readOnly)
                directory.UnixFileMode = original & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
            var (exit, output) = await RunAsync(probe, "about");
            Assert.True(exit == 0, output);
            Assert.Contains("maintenance: up", output, StringComparison.Ordinal);
            Assert.Equal(0, (await RunAsync(probe, "config:show", "CACHE_STORE")).Exit);
            Assert.Empty(directory.GetFileSystemInfos());
        }
        finally
        {
            if (!OperatingSystem.IsWindows() && readOnly)
                directory.UnixFileMode = original;
        }
    }

    [Fact]
    public async Task FileMaintenanceSurvivesBrokenApplicationRegistration()
    {
        WriteEnv();
        var probe = new StartProbe(static _ => throw new InvalidOperationException("broken registration"));
        var mode = new FileMaintenanceMode(workspace.FullName);
        Assert.Equal(0, (await RunAsync(probe, "down")).Exit);
        Assert.True(await mode.IsActiveAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, (await RunAsync(probe, "up")).Exit);
        Assert.False(await mode.IsActiveAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MaintenanceCommandsUseTheRegisteredModeWithoutStartingTheHost(bool keyed)
    {
        WriteEnv(("MAINTENANCE_DRIVER", keyed ? "custom" : "file"));
        var mode = new FileMaintenanceMode(workspace.CreateSubdirectory("override").FullName);
        var probe = new StartProbe(services =>
        {
            if (keyed)
                services.AddKeyedSingleton<IMaintenanceMode>("custom", mode);
            else
                services.AddSingleton<IMaintenanceMode>(mode);
        });
        Assert.Equal(0, (await RunAsync(probe, "down")).Exit);
        Assert.True(await mode.IsActiveAsync(TestContext.Current.CancellationToken));
        Assert.Contains("maintenance: down", (await RunAsync(probe, "about")).Output, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync(probe, "up")).Exit);
        Assert.False(await mode.IsActiveAsync(TestContext.Current.CancellationToken));
        Assert.Equal((false, false), (probe.IsBooted, probe.IsStarted));
    }
}
