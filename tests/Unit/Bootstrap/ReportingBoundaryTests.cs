using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Tests.Support.Bootstrap;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

[Collection(ConsoleStreamsGroup.Name)]
public sealed class ReportingBoundaryTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("reporting ");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => workspace.Delete(true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2025", Justification = "The finally block releases and awaits the operation before disposing the writer.")]
    public async Task FailureIsVisibleBeforeAStalledDriverAndShutdownIsBounded(bool stopping)
    {
        var driver = new StalledDriver();
        using var error = new StringWriter();
        using var diagnostic = new StringWriter();
        using var output = new StringWriter();
        var stdout = System.Console.Out;
        System.Console.SetOut(output);
        var previous = System.Console.Error;
        System.Console.SetError(diagnostic);
        var run = RunAsync(services =>
        {
            services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromMilliseconds(500));
            services.AddKeyedSingleton<ILogDriver>("single", (provider, _) =>
            {
                driver.Lifetime = provider.GetRequiredService<IHostApplicationLifetime>();
                return driver;
            });
        }, error);
        try
        {
            await driver.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Contains("Scheduled task broken failed.", error.ToString(), StringComparison.Ordinal);
            if (stopping)
                driver.Lifetime!.StopApplication();
            Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(stopping ? 2 : 8), Token));
            Assert.DoesNotContain("   at ", output.ToString(), StringComparison.Ordinal);
            Assert.Equal("Exception report was not delivered.", diagnostic.ToString().Trim());
        }
        finally
        {
            System.Console.SetOut(stdout);
            System.Console.SetError(previous);
            driver.Release.TrySetResult();
            await run.ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task ACallbackThatNeverEndsCannotKeepACommandRunning()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        var run = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithExceptions(exceptions => exceptions.Report<IOException>(_ => release.Task))
            .WithRouting(console: schedule => schedule.Call("broken", _ => throw new IOException("private")))
            .CreateConsole(workspace.FullName).RunAsync(["schedule:run"], TextWriter.Null, TextWriter.Null, null, Token);
        try
        {
            Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(15), Token));
        }
        finally
        {
            release.TrySetResult();
            await run.ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task ADriverThatFailsAtOnceIsMentionedOncePerMinute()
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        using var output = new StringWriter();
        var previous = System.Console.Out;
        var app = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithProviders(() => [new Provider(services => services.AddKeyedSingleton<ILogDriver>("single", new BrokenDriver()))]);
        try
        {
            System.Console.SetOut(output);
            using var host = ConsoleHost.Build(app, workspace.FullName, app.LoadConfiguration(workspace.FullName),
                new Framework.Console.CommandSignatureAttribute("queue:work", "test"));
            var handler = host.Services.GetRequiredService<IApplicationExceptionHandler>();
            foreach (var name in new[] { "first", "second", "third" })
                await handler.ReportAsync(new IOException(name), Token);
        }
        finally
        {
            System.Console.SetOut(previous);
        }
        Assert.Equal(2, output.ToString().Split("Exception handler callback failed.").Length);
        Assert.DoesNotContain("private-disk", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class BrokenDriver : ILogDriver
    {
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken) => throw new IOException("private-disk");
    }

    [Fact]
    public async Task AListenerCannotRecursivelyReportItsFailure()
    {
        var calls = 0;
        using var error = new StringWriter();
        var exit = await RunAsync(services => services.AddSingleton<ILogListener>(provider =>
            new RecursiveListener(provider, () => ++calls)), error);
        Assert.Equal(1, exit);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ADescriptionCannotInjectASecondLine()
    {
        using var services = new ServiceCollection().AddSingleton<IFailureDescriber>(new Description()).BuildServiceProvider();
        using var error = new StringWriter();
        Assert.Equal(1, await CommandFailure.ReportAsync(new IOException("private"), services, error));
        Assert.Equal("safe  line ", error.ToString().TrimEnd('\r', '\n'));
    }

    private sealed class Description : IFailureDescriber
    {
        public string Describe(Exception exception) => "safe\r\nline\u001b";
    }

    [Fact]
    public async Task StoppingTheHostReportsTheFailureWhileItsServicesAreAlive()
    {
        using var error = new StringWriter();
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        var app = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithProviders(() => [new Provider(services => services.AddHostedService(_ => new BrokenStop()))]);
        var exit = await app.CreateConsole(workspace.FullName).RunAsync(["schedule:run"], TextWriter.Null, error, null, Token);
        Assert.Equal(1, exit);
        await AssertReportedAsync(error, "private-stop");
    }

    private async Task AssertReportedAsync(StringWriter error, string detail)
    {
        Assert.DoesNotContain(detail, error.ToString(), StringComparison.Ordinal);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(workspace.FullName, "storage", "logs"), "*.log"));
        Assert.Single(await File.ReadAllLinesAsync(path, Token).ConfigureAwait(true), line => line.Contains(detail, StringComparison.Ordinal));
    }

    private sealed class BrokenStop : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => throw new IOException("private-stop");
    }

    [Theory]
    [InlineData(BackgroundServiceExceptionBehavior.Ignore)]
    [InlineData(BackgroundServiceExceptionBehavior.StopHost)]
    public async Task BackgroundFailureIsReportedOnce(BackgroundServiceExceptionBehavior behavior)
    {
        using var error = new StringWriter();
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        using var service = new BrokenService();
        var app = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithProviders(() => [new Provider(services =>
            {
                services.Configure<HostOptions>(options => options.BackgroundServiceExceptionBehavior = behavior);
                services.AddHostedService(_ => service);
            })])
            .WithRouting(console: schedule => schedule.Call("start", async token =>
            {
                service.Start.TrySetResult();
                await service.ExecuteTask!.ContinueWith(static task => _ = task.Exception, token, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
            }));
        await app.CreateConsole(workspace.FullName).RunAsync(["schedule:run"], TextWriter.Null, error, null, Token);
        await AssertReportedAsync(error, "private-service");
    }

    private sealed class BrokenService : BackgroundService
    {
        internal TaskCompletionSource Start { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Start.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
            throw new IOException("private-service");
        }
    }

    private Task<int> RunAsync(Action<IServiceCollection> configure, TextWriter error)
    {
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        return ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithProviders(() => [new Provider(configure)])
            .WithRouting(console: schedule => schedule.Call("broken", _ => throw new IOException("private")))
            .CreateConsole(workspace.FullName).RunAsync(["schedule:run"], TextWriter.Null, error, null, Token);
    }

    [Fact]
    public async Task ShutdownSharesOneDeadlineAndWarnsOnceForMultipleUndeliveredReports()
    {
        using var diagnostic = new StringWriter();
        var previous = System.Console.Error;
        var driver = new StalledDriver();
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string> { ["LOG_CHANNEL"] = "single" });
        var app = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithProviders(() => [new Provider(services =>
        {
            services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromMilliseconds(500));
            services.AddKeyedSingleton<ILogDriver>("single", driver);
        })]);
        using var host = ConsoleHost.Build(app, workspace.FullName, app.LoadConfiguration(workspace.FullName), null);
        var handler = host.Services.GetRequiredService<IApplicationExceptionHandler>();
        try
        {
            System.Console.SetError(diagnostic);
            host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
            await Task.Delay(TimeSpan.FromMilliseconds(500), Token);
            await handler.ReportAsync(new IOException("first"), Token);
            await handler.ReportAsync(new IOException("second"), Token);
            Assert.False(driver.Entered.Task.IsCompleted);
            Assert.Equal("Exception report was not delivered.", diagnostic.ToString().Trim());
        }
        finally
        {
            driver.Release.TrySetResult();
            System.Console.SetError(previous);
        }
    }

    private sealed class Provider(Action<IServiceCollection> configure) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => configure(services);
    }

    [Fact]
    public async Task SlowDriverHasFiveSecondsToFinish()
    {
        var driver = new SlowDriver();
        using var error = new StringWriter();
        Assert.Equal(1, await RunAsync(services => services.AddKeyedSingleton<ILogDriver>("single", driver), error));
        Assert.True(driver.Delivered);
    }

    private sealed class SlowDriver : ILogDriver
    {
        internal bool Delivered { get; private set; }

        public async Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            Delivered = true;
        }
    }

    private sealed class StalledDriver : ILogDriver
    {
        internal IHostApplicationLifetime? Lifetime { get; set; }
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            return Release.Task;
        }
    }

    private sealed class RecursiveListener(IServiceProvider services, Func<int> count) : ILogListener
    {
        public async ValueTask OnLoggedAsync(LogEntry entry, CancellationToken cancellationToken = default)
        {
            if (count() < 5)
                await services.GetRequiredService<IApplicationExceptionHandler>()
                    .ReportAsync(new IOException("listener"), cancellationToken).ConfigureAwait(false);
        }
    }
}
