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

    [Theory]
    [InlineData("schedule:run")]
    [InlineData("schedule:test --name=broken")]
    public async Task ScheduleFailureReportsOnceAndNamesTheTask(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(fixture.PathName, LocalSettings(fixture, "array"), token);
        var console = Bare.WithRouting(console: schedule =>
        {
            schedule.Call("broken", (_, _) => throw new InvalidOperationException("private-task"));
            schedule.Call("healthy", (_, _) => Task.CompletedTask);
        }).CreateConsole(fixture.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await console.RunAsync(command.Split(' '), output, error, null, token));
        Assert.Equal("Scheduled task broken failed.", error.ToString().Trim());
        Assert.DoesNotContain("private-task", output.ToString(), StringComparison.Ordinal);
        if (command == "schedule:run")
            Assert.Contains("Dispatched healthy.", output.ToString(), StringComparison.Ordinal);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Root, "storage", "logs"), "*.log"));
        Assert.Contains("private-task", Assert.Single(await File.ReadAllLinesAsync(path, token)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AUTH_GUARD", "jwt", "Authentication.Jwt", "about", "queue:work --once")]
    [InlineData("AUTH_GUARD", "oauth", "OAuth", "about", "queue:work --once")]
    [InlineData("QUEUE_CONNECTION", "redis", "Queue.Redis", "queue:work redis --once")]
    [InlineData("QUEUE_CONNECTION", "database", "Queue.Database", "queue:work database --once")]
    [InlineData("DB_CONNECTION", "pgsql", "Database.Postgres", "make:migration items")]
    [InlineData("DB_CONNECTION", "sqlite", "Database.Sqlite", "make:migration items")]
    public async Task MissingPackageIsActionable(string key, string name, string package, params string[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var settings = LocalSettings(fixture, "array");
        if (key != "QUEUE_CONNECTION")
            settings += $"\n{key}={name}\n";
        await File.WriteAllTextAsync(fixture.PathName, settings, token);
        var expected = $"{key}={name} needs package Larasharp.{package}.";
        if (key == "AUTH_GUARD")
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                Bare.RunConsoleHostAsync(fixture.Root, (_, _) => Task.CompletedTask, token));
            Assert.Equal(expected, error.Message);
        }
        foreach (var command in commands)
        {
            using var error = new StringWriter();
            Assert.Equal(1, await Bare.CreateConsole(fixture.Root).RunAsync(command.Split(' '), TextWriter.Null, error, null, token));
            Assert.Equal(expected, error.ToString().Trim());
        }
    }

    [Theory]
    [InlineData("AUTH_GUARD=private", "about", "Registered: null.")]
    [InlineData("DB_CONNECTION=private", "make:migration items", "DB_CONNECTION names a driver that no installed package registers.")]
    [InlineData("", "queue:work private --once", "Registered: ")]
    [InlineData("APP_TIMEZONE=private", "about", "APP_TIMEZONE")]
    public async Task SettingErrorsKeepNamesAndHideUnknownValues(string setting, string input, string expected)
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        ArgumentNullException.ThrowIfNull(input);
        var settings = LocalSettings(fixture, "array");
        await File.WriteAllTextAsync(fixture.PathName, settings + $"\n{setting}\n", token);
        using var error = new StringWriter();
        Assert.Equal(1, await Bare.CreateConsole(fixture.Root).RunAsync(input.Split(' '), TextWriter.Null, error, null, token));
        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnexpectedFailuresArePrivateAndLogged(bool timeout)
    {
        using var fixture = new Fixture();
        Exception failure = timeout ? new TaskCanceledException("PRIVATE_SECRET") : new InvalidDataException("PRIVATE_SECRET");
        var console = Bare.WithProviders(() => [new FailingBoot(failure)]).CreateConsole(fixture.Root);
        using var error = new StringWriter();
        Assert.Equal(1, await console.RunAsync(["cache:clear"], TextWriter.Null, error, null, TestContext.Current.CancellationToken));
        Assert.Contains("Runtime command failed.", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_SECRET", error.ToString(), StringComparison.Ordinal);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Root, "storage", "logs"), "*.log"));
        var logged = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.Contains("PRIVATE_SECRET", logged, StringComparison.Ordinal);
        Assert.Contains("FailingBoot.BootAsync", logged, StringComparison.Ordinal);
    }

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

    [Theory]
    [InlineData("secret.123")]
    [InlineData("secret123")]
    public async Task GuardCheckDoesNotCreateOtherGuards(string guard)
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var settings = LocalSettings(fixture, "array").Replace("HASH_DRIVER=bcrypt", "", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, settings + $"\nAUTH_GUARD={guard}\n", token);
        var console = Bare.WithPackages(static () => [new Larasharp.Framework.Authentication.JwtAuthenticationServiceProvider()])
            .CreateConsole(fixture.Root);
        using var error = new StringWriter();
        Assert.Equal(1, await console.RunAsync(["about"], TextWriter.Null, error, null, token));
        Assert.Equal("AUTH_GUARD names a driver that no installed package registers. Registered: jwt, null.", error.ToString().Trim());
    }

    [Fact]
    public async Task MissingDatabasePackageDoesNotHideOtherDriverErrors()
    {
        using var fixture = new Fixture();
        var token = TestContext.Current.CancellationToken;
        var settings = LocalSettings(fixture, "array").Replace("QUEUE_CONNECTION=sync", "QUEUE_CONNECTION=private", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, settings + "\nDB_CONNECTION=sqlite\nAUTH_GUARD=private\n", token);
        var console = Bare.WithPackages(static () => [new DatabaseQueueServiceProvider()]).CreateConsole(fixture.Root);
        using var error = new StringWriter();
        Assert.Equal(1, await console.RunAsync(["about"], TextWriter.Null, error, null, token));
        Assert.Equal(string.Join(Environment.NewLine,
            "DB_CONNECTION=sqlite needs package Larasharp.Database.Sqlite.",
            "QUEUE_CONNECTION names a driver that no installed package registers. Registered: null, sync.",
            "AUTH_GUARD names a driver that no installed package registers. Registered: null."), error.ToString().Trim());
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
        Assert.Contains("System.Net.Http.HttpRequestException", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("OptionalPackageTests.cs:line", output.ToString(), StringComparison.Ordinal);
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
