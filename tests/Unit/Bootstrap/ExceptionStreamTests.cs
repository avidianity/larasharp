using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Queue;
using Larasharp.Framework.Queue;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

[Collection(ConsoleStreamsGroup.Name)]
public sealed class ExceptionStreamTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("exception streams ");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => workspace.Delete(true);

    [Theory]
    [InlineData("schedule:run", "Scheduled task broken failed.", "System.InvalidOperationException")]
    [InlineData("queue:work --once", "The worker for queue connection database failed. The server does not answer. Check that it runs, and check DB_HOST and DB_PORT.", "Npgsql.NpgsqlException")]
    [InlineData("http", null, "System.InvalidOperationException")]
    public async Task OnlyTheSelectedChannelReceivesTheException(string command, string? message, string detail)
    {
        ArgumentNullException.ThrowIfNull(command);
        foreach (var channel in new[] { "stderr", "stdout", "daily" })
            await CheckAsync(command, message, detail, channel);
    }

    [Fact]
    public async Task LostOwnershipAndUnknownEventsRemainVisible()
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        using var output = new StringWriter();
        var previous = System.Console.Out;
        try
        {
            System.Console.SetOut(output);
            var definition = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly);
            using var host = ConsoleHost.Build(definition, workspace.FullName, definition.LoadConfiguration(workspace.FullName),
                new Framework.Console.CommandSignatureAttribute("queue:work", "test"));
            var logger = host.Services.GetRequiredService<ILogger<QueueManager>>();
            await Harness.RunAsync(Harness.Memory, async harness =>
            {
                var queue = harness.Manager(new FakeQueueDriver { OnDeleteOwned = _ => Task.FromResult(false) }, logger: logger);
                await queue.DispatchAsync(new RecordJob { Name = "owned" }, Token).ConfigureAwait(false);
                var worker = new Framework.Queue.Workers.Worker(queue, new Framework.Queue.Workers.WorkerOptions());
                await worker.RunNextAsync(Token).ConfigureAwait(false);
            });
            foreach (var category in new[] { typeof(QueueManager).FullName!, typeof(Framework.Foundation.ExceptionHandler).FullName!,
                "Microsoft.Extensions.Hosting.Internal.Host", "Microsoft.Extensions.Diagnostics.HealthChecks.DefaultHealthCheckService" })
                host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category).Log(LogLevel.Warning,
                    new EventId(12345, "FutureEvent"), category, null, static (state, _) => state);
        }
        finally
        {
            System.Console.SetOut(previous);
        }
        Assert.Contains("reservation ownership was lost", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(4, output.ToString().Split("[12345]", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void EveryQueueAndScheduleEventHasAConsoleDecision()
    {
        var events = new[] { typeof(JobsLog), typeof(Framework.Scheduling.ScheduleLog) }
            .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            .Select(method => method.Name).Order(StringComparer.Ordinal);
        string[] visible = ["Processed", "LostOwnership", "Postponed", "Stopped", "TimedOut", "Scheduled", "Skipped"];
        string[] reported = ["Failed", "WorkerError", "Released", "ScheduleFailed", "SchedulePruneFailed"];
        Assert.Equal(visible.Concat(reported).Order(StringComparer.Ordinal), events);
    }

    private async Task CheckAsync(string command, string? message, string detail, string channel)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["LOG_CHANNEL"] = channel };
        if (command == "queue:work --once")
        {
            settings["QUEUE_CONNECTION"] = "database";
            settings["DB_CONNECTION"] = "pgsql";
            settings["DB_HOST"] = "127.0.0.1";
            settings["DB_PORT"] = "1";
            settings["DB_PASSWORD"] = "test";
        }
        TestEnvFile.Write(workspace.FullName, settings);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var (stdout, stderr) = (System.Console.Out, System.Console.Error);
        try
        {
            System.Console.SetOut(output);
            System.Console.SetError(error);
            if (command == "http")
                await RequestAsync().ConfigureAwait(true);
            else
                await CommandAsync(command).ConfigureAwait(true);
        }
        finally
        {
            System.Console.SetOut(stdout);
            System.Console.SetError(stderr);
        }

        var lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (message is not null)
            Assert.Contains(message, lines);
        var report = channel switch
        {
            "stderr" => error.ToString(),
            "stdout" => output.ToString(),
            _ => await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(workspace.FullName, "storage", "logs"), "*.log")), Token).ConfigureAwait(true),
        };
        var entries = report.Split('\n');
        var entry = Assert.Single(entries, line => line.Contains("exception.reported", StringComparison.Ordinal));
        Assert.Single(entries, line => line.Contains(detail, StringComparison.Ordinal));
        Assert.Contains(detail, entry, StringComparison.Ordinal);
        Assert.Contains("   at ", entry, StringComparison.Ordinal);
        var other = (channel == "stdout" ? "" : output.ToString()) + (channel == "stderr" ? "" : error.ToString());
        Assert.DoesNotContain(detail, other, StringComparison.Ordinal);
    }

    private async Task CommandAsync(string command)
    {
        var app = ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All)
            .WithRouting(console: schedule => schedule.Call("broken", (_, _) => throw new InvalidOperationException("private-task")));
        var exit = await app.CreateConsole(workspace.FullName).RunAsync(command.Split(' '), System.Console.Out, System.Console.Error, null, Token).ConfigureAwait(true);
        Assert.Equal(1, exit);
    }

    [Fact]
    public async Task SyncDispatchReportsTheRouteAndOriginalStackOnce()
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single", ["QUEUE_CONNECTION"] = "sync" });
        await RequestAsync("/v1/sync-failure");
        var path = Assert.Single(Directory.GetFiles(Path.Combine(workspace.FullName, "storage", "logs"), "*.log"));
        var entry = Assert.Single(await File.ReadAllLinesAsync(path, Token), line => line.Contains("exception.reported", StringComparison.Ordinal));
        Assert.Contains("/v1/sync-failure", entry, StringComparison.Ordinal);
        Assert.Contains("FlakyJob.HandleAsync", entry, StringComparison.Ordinal);
    }

    private async Task RequestAsync(string path = "/v1/failure")
    {
        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(FailureController))(services);
                services.AddSingleton<Journal>();
                var registry = (JobRegistry)services.Last(service => service.ServiceType == typeof(JobRegistry)).ImplementationInstance!;
                registry.Add(typeof(FlakyJob));
            },
        };
        var app = Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0"], setup, workspace.FullName);
        await using var lifetime = app.ConfigureAwait(true);
        await app.StartAsync(Token).ConfigureAwait(true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Token).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await app.StopAsync(Token).ConfigureAwait(true);
    }
}
