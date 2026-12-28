using Larasharp.App.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Data.Sqlite;
using Npgsql;
using StackExchange.Redis;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

public sealed class OptionalPackageTests
{
    private static ApplicationDefinition Bare => ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly);

    private static string LocalSettings(Fixture fixture, string store) =>
        string.Join('\n', File.ReadLines(fixture.PathName).Where(static line => !line.StartsWith("DB_", StringComparison.Ordinal)))
            .Replace("CACHE_STORE=array", $"CACHE_STORE={store}", StringComparison.Ordinal);

    [Fact]
    public async Task PublishUsesInstalledPackagesBeforeSettingsExist()
    {
        using var workspace = new TempWorkspace();
        var console = Bare.WithPackages(static () => [new PostgresDatabaseServiceProvider(), new DatabaseQueueServiceProvider()])
            .CreateConsole(workspace.Root);
        using var output = new StringWriter();
        var exit = await console.RunAsync(["migrations:publish"], output, output, null, TestContext.Current.CancellationToken);
        Assert.True(exit == 0, output.ToString());
        Assert.NotEmpty(Directory.GetFiles(workspace.PathOf("database", "migrations", "pgsql"), "*.sql"));
    }

    [Fact]
    public async Task ProcessLocalHostStartsWithoutPackages()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.PathName, LocalSettings(fixture, "array"), TestContext.Current.CancellationToken);
        await Bare.RunConsoleHostAsync(fixture.Root, (services, _) =>
        {
            Assert.Empty(services.GetKeyedServices<IDatabaseDriver>(KeyedService.AnyKey));
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MissingCachePackageNamesTheInstallTarget()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.PathName, LocalSettings(fixture, "redis"), TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            Bare.RunConsoleHostAsync(fixture.Root, (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken));
        Assert.Equal("CACHE_STORE=redis needs package Larasharp.Cache.Redis.", error.Message);
    }

    [Fact]
    public async Task NetworkFailureDoesNotExposeTheRequest()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter();
        var console = Bare.WithConfig(static _ => throw new HttpRequestException("private-token")).CreateConsole(fixture.Root);
        var exit = await console.RunAsync(["about"], output, output, null, TestContext.Current.CancellationToken);
        Assert.Equal(1, exit);
        Assert.Contains("Runtime command failed.", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private-token", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pgsql", "DB_PASSWORD and DB_SSLMODE")]
    [InlineData("sqlite", "DB_DATABASE")]
    [InlineData("redis", "REDIS_CONNECTION")]
    [InlineData("network", "Runtime command failed.")]
    public async Task PackagesDescribeOnlyTheirOwnFailures(string source, string expected)
    {
        const string secret = "private-token";
        Exception failure = source switch
        {
            "pgsql" => new NpgsqlException(secret),
            "sqlite" => new SqliteException(secret, 14),
            "redis" => new RedisServerException(RedisErrorKind.NoAuth, CommandFlags.None, secret),
            _ => new HttpRequestException(secret),
        };
        using var fixture = new Fixture();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var console = Bare.WithPackages(Packages.All).WithProviders(() => [new FailingBoot(failure)]).CreateConsole(fixture.Root);
        var exit = await console.RunAsync(["cache:clear"], output, error, null, TestContext.Current.CancellationToken);
        Assert.Equal(1, exit);
        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, output.ToString(), StringComparison.Ordinal);
    }

    private sealed class FailingBoot(Exception failure) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) { }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) => throw failure;
    }
}
