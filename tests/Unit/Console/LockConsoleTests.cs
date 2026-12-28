using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Queue;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class LockConsoleTests : IDisposable
{
    private const string Repair = "Set CACHE_STORE to a shared cache and configure its server.";
    private const string SharedError = "The queue connection 'orders' is shared across servers, but no lock store reaches them all. " + Repair;
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("lock commands ");

    public void Dispose() => workspace.Delete(true);

    [Theory]
    [InlineData("schedule:run", "OnOneServer")]
    [InlineData("schedule:work", "WithoutOverlapping")]
    [InlineData("schedule:test", "OnOneServer")]
    [InlineData("reports:send", "--isolated")]
    public async Task ProcessLocksExplainTheRepair(string command, string feature)
    {
        var definition = Create().WithRouting(console: schedule =>
        {
            var job = schedule.Call("reports", _ => throw new InvalidOperationException("must not run"));
            if (feature == "OnOneServer")
                job.OnOneServer();
            else if (feature == "WithoutOverlapping")
                job.WithoutOverlapping();
        });
        string[] args = command switch
        {
            "schedule:test" => [command, "--name=reports"],
            "reports:send" => [command, "--isolated"],
            _ => [command],
        };
        var subject = command == "reports:send" ? "command 'reports:send'" : "task 'reports'";
        await RefusesAsync(definition, args, $"The {subject} uses {feature}, but the lock store reaches only this process. {Repair}").ConfigureAwait(true);
    }

    [Theory]
    [InlineData("queue:work")]
    [InlineData("serve")]
    public Task SharedQueueFailsBeforeWork(string command) =>
        RefusesAsync(Create(shared: true), command == "serve" ? ["serve", "--urls=http://127.0.0.1:0"] : ["queue:work", "--once"], SharedError);

    [Theory]
    [InlineData("CACHE_STORE", "array, database, null, redis")]
    [InlineData("QUEUE_CONNECTION", "null, sync")]
    public async Task MissingPackagesHidePastedSecrets(string setting, string registered)
    {
        var definition = Create();
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal) { [setting] = "host=db;password=private" });
        await RefusesAsync(definition, ["schedule:run"],
            $"{setting} names a driver that no installed package registers. Registered: {registered}.").ConfigureAwait(true);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await definition.CreateConsole(workspace.FullName).RunAsync(["about"], output, error));
        Assert.Equal($"{setting} names a driver that no installed package registers. Registered: {registered}.", error.ToString().Trim());
        Assert.DoesNotContain("private", output.ToString() + error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("route:list")]
    [InlineData("contract:generate")]
    [InlineData("contract:check")]
    public async Task ContractHostFailuresHideApplicationMessages(string command)
    {
        var definition = Create().WithRouting(api: _ => throw new InvalidOperationException("PRIVATE_ROUTE"));
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await definition.CreateConsole(workspace.FullName).RunAsync([command], TextWriter.Null, error);
        Assert.Equal(1, exit);
        var text = error.ToString();
        Assert.StartsWith(RuntimeCommands.Message("failed"), text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", text, StringComparison.Ordinal);
        Assert.Contains("LockConsoleTests.cs:line", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_ROUTE", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("about")]
    [InlineData("queue:work", "--once")]
    public async Task StartupListsAllUnknownDrivers(params string[] args)
    {
        var definition = Create();
        string[] settings = ["CACHE_STORE", "DB_CONNECTION", "QUEUE_CONNECTION", "AUTH_GUARD"];
        TestEnvFile.Write(workspace.FullName, settings.ToDictionary(key => key, key => "private" + key, StringComparer.Ordinal));
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(1, await definition.CreateConsole(workspace.FullName).RunAsync(args, TextWriter.Null, error));
        var text = error.ToString();
        Assert.DoesNotContain("private", text, StringComparison.OrdinalIgnoreCase);
        var lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(settings.Length, lines.Length);
        foreach (var key in settings)
            Assert.Contains(lines, line => line.StartsWith(key + " ", StringComparison.Ordinal) && line.Contains("Registered: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FrameworkCommandChecksIsolation()
    {
        var definition = Create();
        var registry = CommandRegistry.Create(workspace.FullName);
        RuntimeCommands.RegisterFramework(registry, definition, workspace.FullName, typeof(SendReports), "Send reports");
        var result = await registry.CallAsync("reports:send", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"The command 'reports:send' uses --isolated, but the lock store reaches only this process. {Repair}{Environment.NewLine}", result.Error);
    }

    [Fact]
    public Task ScheduledArgumentsStayPrivate() =>
        RefusesAsync(Create().WithRouting(console: schedule => schedule.Command("reports:send", "--password=private").OnOneServer()),
            ["schedule:run"], $"The task 'reports:send' uses OnOneServer, but the lock store reaches only this process. {Repair}");

    [Theory]
    [InlineData("serve")]
    [InlineData("schedule:run")]
    [InlineData("queue:work")]
    public async Task UnmarkedStartupFailuresStayPrivate(string command)
    {
        var definition = Create().WithConfig(static _ =>
            throw new InvalidDataException("password=private", new IOException("private")));
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await definition.CreateConsole(workspace.FullName).RunAsync([command], TextWriter.Null, error);
        Assert.Equal(1, exit);
        var text = error.ToString();
        Assert.StartsWith(RuntimeCommands.Message("failed"), text, StringComparison.Ordinal);
        Assert.Contains("System.IO.InvalidDataException", text, StringComparison.Ordinal);
        Assert.Contains("System.IO.IOException", text, StringComparison.Ordinal);
        Assert.Contains("LockConsoleTests.cs:line", text, StringComparison.Ordinal);
        Assert.DoesNotContain("private", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RouteSetupFailureKeepsItsMessagePrivate()
    {
        var definition = Create().WithRouting(api: _ => throw new InvalidOperationException("password=private"));
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await definition.CreateConsole(workspace.FullName).RunAsync(["serve", "--urls=http://127.0.0.1:0"], TextWriter.Null, error);
        Assert.Equal(1, exit);
        Assert.StartsWith(RuntimeCommands.Message("failed"), error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("password=private", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public Task UnmarkedFailuresStayPrivate() => RefusesAsync(Create(), ["reports:send"], RuntimeCommands.Message("failed"));

    private ApplicationDefinition Create(bool shared = false)
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DB_PASSWORD"] = "",
            ["REDIS_CONNECTION"] = "",
            ["QUEUE_CONNECTION"] = "sync",
            ["CACHE_STORE"] = "array",
        });
        return ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All).WithProviders(() => [new ReportsProvider(shared)]);
    }

    private async Task RefusesAsync(ApplicationDefinition definition, string[] args, string expected)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        var exit = await definition.CreateConsole(workspace.FullName).RunAsync(args, TextWriter.Null, error, null, stop.Token).ConfigureAwait(true);
        Assert.Equal(1, exit);
        Assert.Equal(expected + Environment.NewLine, error.ToString());
    }

    private sealed class ReportsProvider(bool shared) : IServiceProviderModule, ICommandProvider
    {
        public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(SendReports)];

        public void Register(IServiceCollection services)
        {
            services.AddScoped(_ => new SendReports());
            if (shared)
                services.AddSingleton(new QueueConnection("orders", new FakeQueueDriver { Reach = StoreReach.Everywhere }));
        }
    }

    [CommandSignature("reports:send", "Send reports")]
    private sealed class SendReports : IIsolatableCommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("password=private");
    }
}
