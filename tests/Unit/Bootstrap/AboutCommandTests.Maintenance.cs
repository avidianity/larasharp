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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InaccessibleStorageDoesNotLookLikeAnEmptyStore(bool database)
    {
        if (OperatingSystem.IsWindows())
            return;
        var folder = workspace.CreateSubdirectory("private");
        WriteEnv(("DB_CONNECTION", "sqlite"), ("DB_DATABASE", Path.Combine(folder.FullName, "app.sqlite")),
            ("CACHE_STORE", "database"), ("MAINTENANCE_DRIVER", database ? "cache" : "file"));
        if (!database)
            folder = workspace.CreateSubdirectory("storage/framework");
        var probe = new StartProbe(static _ => { });
        Assert.Equal(0, (await RunAsync(probe, "down")).Exit);
        var original = folder.UnixFileMode;
        try
        {
            folder.UnixFileMode = UnixFileMode.None;
            var report = await RunStreamsAsync(probe, "about");
            var up = await RunStreamsAsync(probe, "up");
            Assert.Contains("maintenance: unknown", report.Output, StringComparison.Ordinal);
            Assert.Contains("inaccessible", report.Error, StringComparison.Ordinal);
            Assert.Equal(1, up.Exit);
            Assert.Contains("inaccessible", up.Error, StringComparison.Ordinal);
        }
        finally
        {
            folder.UnixFileMode = original;
        }
        Assert.Contains("maintenance: down", (await RunAsync(probe, "about")).Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRegistrationPreservesKnownMaintenanceAndWarns(bool custom)
    {
        WriteEnv();
        var mode = new FileMaintenanceMode(custom ? workspace.CreateSubdirectory("custom").FullName : workspace.FullName);
        var probe = new StartProbe(services =>
        {
            if (custom)
                services.AddSingleton<IMaintenanceMode>(mode);
            throw new InvalidOperationException("secret");
        });
        foreach (var command in new[] { "down", "up" })
        {
            var result = await RunStreamsAsync(probe, command);
            Assert.Equal(0, result.Exit);
            Assert.Equal(command == "down", await mode.IsActiveAsync(TestContext.Current.CancellationToken));
            Assert.Contains("registration failed", result.Error, StringComparison.Ordinal);
            Assert.Contains("maintenance mode changed", result.Error, StringComparison.Ordinal);
            Assert.Contains("FileMaintenanceMode", result.Error, StringComparison.Ordinal);
            Assert.Contains(custom ? "application override" : "driver 'file'", result.Error, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", result.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AboutNamesTheBrokenMaintenanceDriver()
    {
        WriteEnv(("MAINTENANCE_DRIVER", "custom"));
        var probe = new StartProbe(services => services.AddKeyedSingleton<IMaintenanceMode>("custom",
            static (_, _) => throw new IOException("secret")));
        var result = await RunStreamsAsync(probe, "about");
        Assert.Contains("maintenance: unknown", result.Output, StringComparison.Ordinal);
        Assert.Contains("maintenance driver 'custom'", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("cache store", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfiguredCacheStillWorksAfterRegistrationFails()
    {
        WriteEnv(("DB_CONNECTION", "sqlite"), ("DB_DATABASE", Path.Combine(workspace.FullName, "app.sqlite")),
            ("CACHE_STORE", "database"), ("MAINTENANCE_DRIVER", "cache"));
        var broken = new StartProbe(static _ => throw new InvalidOperationException("broken registration"));
        var normal = new StartProbe(static _ => { });
        foreach (var command in new[] { "down", "up" })
        {
            var result = await RunStreamsAsync(broken, command);
            Assert.True(result.Exit == 0, result.Error);
            Assert.Contains("registration failed", result.Error, StringComparison.Ordinal);
            Assert.Contains("CacheMaintenanceMode", result.Error, StringComparison.Ordinal);
            Assert.Contains("driver 'cache'", result.Error, StringComparison.Ordinal);
            Assert.Contains("maintenance: " + command, (await RunAsync(normal, "about")).Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task DirectoryCannotServeAsAMaintenanceMarker()
    {
        WriteEnv();
        workspace.CreateSubdirectory("storage/framework/down");
        var mode = new FileMaintenanceMode(workspace.FullName);
        var token = TestContext.Current.CancellationToken;
        var active = await Assert.ThrowsAsync<InvalidDataException>(async () => await mode.IsActiveAsync(token).ConfigureAwait(true));
        var current = await Assert.ThrowsAsync<InvalidDataException>(async () => await mode.CurrentAsync(token).ConfigureAwait(true));
        Assert.Equal(active.Message, current.Message);
        Assert.Contains("directory", active.Message, StringComparison.Ordinal);
        var result = await RunStreamsAsync(new StartProbe(static _ => { }), "about");
        Assert.Contains("maintenance: unknown", result.Output, StringComparison.Ordinal);
        Assert.Contains("directory", result.Error, StringComparison.Ordinal);
    }
}
