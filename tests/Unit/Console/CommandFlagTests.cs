using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Events;
using Larasharp.Framework.Events;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Bootstrap;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

/// <summary>Runs commands in applications that cannot start, because a table is missing or because several servers cannot share the settings.</summary>
public sealed class CommandFlagTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("flags ");
    private readonly string key = EnvEncryption.GenerateKey();

    private string DatabaseFile => Path.Combine(workspace.FullName, "flags.sqlite");

    public void Dispose() => workspace.Delete(true);

    [Theory]
    [InlineData("queue:failed")]
    [InlineData("queue:restart")]
    public async Task MissingQueueTablesNameTheRecoveryCommands(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        WriteEnvironment(isMultiServer: false);
        await File.WriteAllBytesAsync(DatabaseFile, [], TestContext.Current.CancellationToken);
        var (exit, error) = await RunAsync(command);
        Assert.NotEqual(0, exit);
        Assert.Contains("migrations:publish", error, StringComparison.Ordinal);
        Assert.Contains("dotnet run --project app -- migrate", error, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("migrations:publish")).ExitCode);
        Assert.Equal(0, (await RunAsync("migrate")).ExitCode);
        Assert.Equal(0, (await RunAsync(command)).ExitCode);
    }

    [Theory]
    [InlineData("config:show")]
    [InlineData("key:generate")]
    [InlineData("env:encrypt", "env:decrypt --force")]
    [InlineData("config:publish --all")]
    [InlineData("lang:publish")]
    [InlineData("make:migration create_samples")]
    [InlineData("oauth:install")]
    [InlineData("tenant:install")]
    [InlineData("migrate")]
    [InlineData("migrate:status")]
    [InlineData("migrate:rollback")]
    [InlineData("migrate:reset")]
    [InlineData("migrate:refresh")]
    [InlineData("migrate:fresh")]
    [InlineData("db:wipe")]
    [InlineData("db:seed")]
    [InlineData("migrations:publish", "migrations:publish")]
    public async Task CommandWithoutBootRunsWithAnEmptyDatabaseAndRefusedSettings(params string[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        WriteEnvironment(isMultiServer: true);
        await File.WriteAllBytesAsync(DatabaseFile, [], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(workspace.CreateSubdirectory("database/migrations/sqlite").FullName, "20270101000000_items.sql"),
            "-- +migrate Up\ncreate table items (id integer);\n", TestContext.Current.CancellationToken);
        foreach (var command in commands)
        {
            var (exitCode, error) = await RunAsync(command, new TableReader());
            Assert.True(exitCode == 0, $"{command}: {error}");
        }
    }

    [Theory]
    [InlineData("cache:clear")]
    [InlineData("queue:restart")]
    [InlineData("about")]
    [InlineData("down")]
    [InlineData("up")]
    public async Task CommandWithoutTheCheckRunsWithRefusedSettings(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        WriteEnvironment(isMultiServer: true);
        if (command == "queue:restart")
        {
            const string migration = "20260101000001_jobs.sql";
            var root = Larasharp.Framework.Console.ProjectRoot.Find(AppContext.BaseDirectory);
            File.Copy(Path.Combine(root, "database", "migrations", "sqlite", migration),
                Path.Combine(workspace.CreateSubdirectory("database/migrations/sqlite").FullName, migration));
            Assert.Equal(0, (await RunAsync("migrate")).ExitCode);
        }

        var (exitCode, error) = await RunAsync(command);

        Assert.True(exitCode == 0, error);
    }

    [Fact]
    public async Task WorkerNeedsItsTablesAndSafeSettings()
    {
        WriteEnvironment(isMultiServer: false);
        Assert.Equal(0, (await RunAsync("queue:work --once")).ExitCode);
        Assert.NotEqual(0, (await RunAsync("queue:work --once", new TableReader())).ExitCode);

        WriteEnvironment(isMultiServer: true);
        var (exitCode, error) = await RunAsync("queue:work --once");
        Assert.NotEqual(0, exitCode);
        Assert.Contains("APP_MULTI_SERVER", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("oauth:keys --show", true)]
    [InlineData("oauth:install", false)]
    [InlineData("event:list", false)]
    public async Task OnlyAStartedCommandOfAPackageTellsTheObservers(string command, bool isTold)
    {
        ArgumentNullException.ThrowIfNull(command);
        WriteEnvironment(isMultiServer: false);
        var recorder = new Recorder();

        var (exitCode, error) = await RunAsync(command, recorder);

        Assert.True(exitCode == 0, error);
        var name = command.Split(' ')[0];
        Assert.Equal(isTold ? [name, name + " 0"] : [], recorder.Log);
    }

    [Fact]
    public async Task AStartedCommandDispatchesItsEvents()
    {
        WriteEnvironment(isMultiServer: false);
        var listener = new CommandListener();

        var (exitCode, error) = await RunAsync("oauth:keys --show", listener);

        Assert.True(exitCode == 0, error);
        Assert.Equal(["oauth:keys", "oauth:keys 0"], listener.Log);
    }

    [Theory]
    [InlineData("migrate:status")]
    [InlineData("about")]
    [InlineData("oauth:keys --show")]
    public async Task AProviderThatFailsInRegisterIsNamedWithoutTheTextOfItsError(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        WriteEnvironment(isMultiServer: false);

        var (exitCode, error) = await RunAsync(command, new RefusingProvider());

        Assert.Equal(1, exitCode);
        Assert.Contains(typeof(RefusingProvider).FullName!, error, StringComparison.Ordinal);
        Assert.Contains("System.NotSupportedException", error, StringComparison.Ordinal);
        Assert.Contains("CommandFlagTests.cs:line", error, StringComparison.Ordinal);
        Assert.DoesNotContain("password=secret", error, StringComparison.Ordinal);
    }

    private async Task<(int ExitCode, string Error)> RunAsync(string command, params IServiceProviderModule[] providers)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var definition = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithPackages(() => [.. Packages.All(), .. providers, new OAuthServiceProvider(), new TenancyServiceProvider()]);
        string[] arguments = command.StartsWith("env:", StringComparison.Ordinal) ? [.. command.Split(' '), "--key=" + key] : command.Split(' ');
        var exitCode = await definition.CreateConsole(workspace.FullName)
            .RunAsync(arguments, TextWriter.Null, error, input: null, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return (exitCode, error.ToString());
    }

    private void WriteEnvironment(bool isMultiServer) => TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["APP_URL"] = "https://app.test",
        ["OAUTH_CONSENT_URL"] = "https://app.test/consent",
        ["APP_MULTI_SERVER"] = isMultiServer ? "true" : "false",
        ["CACHE_STORE"] = "array",
        ["DB_CONNECTION"] = "sqlite",
        ["DB_DATABASE"] = DatabaseFile,
    });

    private sealed class Recorder : IServiceProviderModule, ICommandObserver
    {
        internal List<string> Log { get; } = [];

        public void Register(IServiceCollection services) => services.AddSingleton<ICommandObserver>(this);

        public Task StartingAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Log.Add(command);
            return Task.CompletedTask;
        }

        public Task FinishedAsync(string command, IReadOnlyList<string> arguments, int exitCode, CancellationToken cancellationToken)
        {
            Log.Add(string.Create(CultureInfo.InvariantCulture, $"{command} {exitCode}"));
            return Task.CompletedTask;
        }
    }

    private sealed class CommandListener : IServiceProviderModule
    {
        internal List<string> Log { get; } = [];

        public void Register(IServiceCollection services)
        {
        }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            using var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<EventDispatcher>()
                .Listen<CommandStarting>(started => Log.Add(started.Command))
                .Listen<CommandFinished>(finished => Log.Add(string.Create(CultureInfo.InvariantCulture, $"{finished.Command} {finished.ExitCode}")));
            return Task.CompletedTask;
        }
    }

    private sealed class RefusingProvider : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => throw new NotSupportedException("password=secret");
    }

    /// <summary>Reads a table when it boots, as a provider of an application can do.</summary>
    private sealed class TableReader : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
        }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
            services.GetRequiredService<IDatabaseManager>().CentralConnection().ExecuteAsync($"select name from settings", cancellationToken: cancellationToken);
    }
}
