using Larasharp.Tests.Support.Queue;
using Larasharp.Framework.Testing;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console;
using Larasharp.Framework.Bootstrap.Console.Commands.Configuration;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Events;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Unit.Events;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class ConsoleRuntimeFeaturesTests
{
    [Theory]
    [InlineData(StoreReach.Process)]
    [InlineData(StoreReach.Machine)]
    [InlineData(StoreReach.Everywhere)]
    public async Task IsolationNeedsAnotherProcess(StoreReach reach)
    {
        using var workspace = new TempWorkspace();
        var store = new DelegatingAtomicStore(new MemoryAtomicStore(TimeProvider.System)) { Reach = reach };
        var registry = CommandRegistry.Create(workspace.Root, source: false).UseAtomics(store);
        registry.Register(new SlowIsolatableCommand(null, null));
        var run = registry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken);
        if (reach == StoreReach.Process)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run).ConfigureAwait(true);
            Assert.Contains("--isolated", error.Message, StringComparison.Ordinal);
        }
        else
            Assert.Equal("ran", (await run.ConfigureAwait(true)).Output.Trim());
    }

    [Fact]
    public async Task ConsoleCommandReturnsCustomExitCodesAndDispatchesLifecycleEvents()
    {
        using var workspace = new TempWorkspace();
        var registry = CommandRegistry.Create(workspace.Root, source: false);
        var events = new RecordingEventDispatcher();
        registry.UseObserver(new CommandEvents(events));
        registry.Register(new StatusConsoleCommand());

        var invalid = await registry.CallAsync("app:status", ["--code=2"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(invalid.Succeeded);
        Assert.Equal(CommandExitCodes.Invalid, invalid.ExitCode);
        Assert.Contains("[WARN] exiting 2", invalid.Output, StringComparison.Ordinal);
        Assert.Equal(["start:app:status:--code=2", "finish:app:status:--code=2:2"], events.Log);

        using var directOut = new StringWriter(CultureInfo.InvariantCulture);
        await new StatusConsoleCommand().HandleAsync(new Arguments(), directOut, TestContext.Current.CancellationToken);
        Assert.Contains("[WARN] exiting 0", directOut.ToString(), StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => registry.Register(new MissingAttributeCommand()));
    }

    [Fact]
    public async Task IsolatableCommandPreventsOverlappingExecutionAndReleasesLock()
    {
        using var workspace = new TempWorkspace();
        var atomics = new SharedAtomicStoreFake(TimeProvider.System);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new SlowIsolatableCommand(entered, gate);
        var registry = CommandRegistry.Create(workspace.Root, source: false).UseAtomics(atomics);
        registry.Register(command);

        var firstTask = registry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        var blockedDefault = await registry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CommandExitCodes.Success, blockedDefault.ExitCode);
        Assert.Empty(blockedDefault.Output);

        var blockedCustom = await registry.CallAsync("app:isolated", ["--isolated=12"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(12, blockedCustom.ExitCode);

        var invalidCode = await registry.CallAsync("app:isolated", ["--isolated=abc"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CommandExitCodes.Failure, invalidCode.ExitCode);
        Assert.Contains("Invalid --isolated exit code", invalidCode.Error, StringComparison.Ordinal);

        var unisolated = await registry.CallAsync("app:isolated", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(unisolated.Succeeded);
        Assert.Equal("ran", unisolated.Output.Trim());

        gate.SetResult();
        var first = await firstTask.ConfigureAwait(true);
        Assert.True(first.Succeeded);
        Assert.Equal("ran", first.Output.Trim());

        var afterRelease = await registry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(afterRelease.Succeeded);
        Assert.Equal("ran", afterRelease.Output.Trim());

        var noStoreRegistry = CommandRegistry.Create(workspace.Root, source: false);
        noStoreRegistry.Register(new SlowIsolatableCommand(null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            noStoreRegistry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CommandDispatcherAndRunnerSupportAliasesIsolationEventsAndTypedCalls()
    {
        var services = new ServiceCollection();
        var atomics = new SharedAtomicStoreFake(TimeProvider.System);
        var events = new RecordingEventDispatcher();

        services.AddSingleton<IAtomicStore>(atomics);
        services.AddSingleton<ICommandObserver>(new CommandEvents(events));
        services.AddScoped<StatusConsoleCommand>();
        services.AddScoped(_ => new FailingIoCommand());
        services.AddSingleton(new ConsoleCommandRunner([typeof(StatusConsoleCommand), typeof(FailingIoCommand)]));
        services.AddScoped<ICommandDispatcher, ConsoleCommandDispatcher>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<ICommandDispatcher>();

        var typed = await dispatcher.CallAsync<StatusConsoleCommand>(["--code=2"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CommandExitCodes.Invalid, typed.ExitCode);

        var byAlias = await dispatcher.CallAsync("status", ["--code=0"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(byAlias.Succeeded);

        var ioFailure = await dispatcher.CallAsync("app:fail-io", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CommandExitCodes.Failure, ioFailure.ExitCode);
        Assert.Contains("disk full", ioFailure.Error, StringComparison.Ordinal);

        Assert.Equal(
            [
                "start:app:status:--code=2",
                "finish:app:status:--code=2:2",
                "start:app:status:--code=0",
                "finish:app:status:--code=0:0",
                "start:app:fail-io:",
            ],
            events.Log);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.CallAsync("app:missing", cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.CallAsync<MissingAttributeCommand>(cancellationToken: TestContext.Current.CancellationToken));

        var runner = scope.ServiceProvider.GetRequiredService<ConsoleCommandRunner>();
        events.Log.Clear();
        var parsedArgs = new Arguments();
        parsedArgs.Add("code", "2");
        var parsedExit = await runner.ExecuteParsedAsync(
            new StatusConsoleCommand(),
            new ConsoleContext(
                parsedArgs,
                new(TextWriter.Null),
                new(TextReader.Null, TextWriter.Null, false),
                ["--code=2"],
                scope.ServiceProvider,
                TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);
        Assert.Equal(CommandExitCodes.Invalid, parsedExit);
        Assert.Equal(["start:app:status:--code=2", "finish:app:status:--code=2:2"], events.Log);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteParsedAsync(
                new MissingAttributeCommand(),
                new ConsoleContext(new Arguments(), new(TextWriter.Null), new(TextReader.Null, TextWriter.Null, false)),
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IsolatedCommandWorksThroughDiWithoutManualAtomicStoreRegistration()
    {
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = EventDeferralTests.CreateEventServices("QUEUE_CONNECTION=sync");
        services.AddAtomicStore(new AtomicStoreCandidate(1, _ => StoreReach.Machine,
            _ => new DelegatingAtomicStore(new MemoryAtomicStore(TimeProvider.System)) { Reach = StoreReach.Machine }));
        services.AddScoped(_ => new SlowIsolatableCommand(entered, gate));
        services.AddSingleton(new ConsoleCommandRunner([typeof(SlowIsolatableCommand)]));
        services.AddScoped<ICommandDispatcher, ConsoleCommandDispatcher>();

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        Assert.NotNull(provider.GetRequiredService<IAtomicStore>());

        using var firstScope = provider.CreateScope();
        var firstTask = firstScope.ServiceProvider.GetRequiredService<ICommandDispatcher>()
            .CallAsync("app:isolated", ["--isolated"], cancellationToken: token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(60), token);

        using var secondScope = provider.CreateScope();
        var blocked = await secondScope.ServiceProvider.GetRequiredService<ICommandDispatcher>()
            .CallAsync("app:isolated", ["--isolated=9"], cancellationToken: token);
        Assert.Equal(9, blocked.ExitCode);

        gate.SetResult();
        var first = await firstTask.ConfigureAwait(true);
        Assert.True(first.Succeeded);
        Assert.Equal("ran", first.Output.Trim());
    }

    [Fact]
    public async Task BootstrapWiringCancellationAndEnvKeyInitializationWork()
    {
        var token = TestContext.Current.CancellationToken;
        using var workspace = new TempWorkspace("larasharp-bootstrap-wiring-");
        var projectRoot = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(projectRoot, ".env.example"), workspace.PathOf(".env.example"));
        EnvironmentFile.Initialize(workspace.Root);

        var envPath = workspace.PathOf(".env");
        var options = SettingsStore.Load(envPath);
        Assert.NotNull(options.Get<EncryptionOptions>().Key);
        Assert.Equal(32, Encrypter.ParseKey(options.Get<EncryptionOptions>().Key!.Reveal()).Length);

        // KeyGenerateCommand appends APP_KEY when .env has no APP_KEY entry.
        var withoutKey = string.Join('\n', (await File.ReadAllLinesAsync(envPath, token))
            .Where(line => !line.StartsWith("APP_KEY=", StringComparison.Ordinal)));
        workspace.WriteOwnerOnly(".env", withoutKey + "\n");
        using var keyOut = new StringWriter(CultureInfo.InvariantCulture);
        await new KeyGenerateCommand(workspace.Root).HandleAsync(new Arguments(), keyOut, token);
        Assert.NotNull(SettingsStore.Load(envPath).Get<EncryptionOptions>().Key);

        // ConsoleHost wires Exceptions.Configure and links caller cancellation token.
        var hasExceptionConfig = false;
        var exit = await Application.Configure().RunConsoleHostAsync(workspace.Root, (services, _) =>
        {
            hasExceptionConfig = services.GetService<Action<ExceptionConfiguration>>() is not null;
            return Task.FromResult(CommandExitCodes.Success);
        }, token);
        Assert.Equal(CommandExitCodes.Success, exit);
        Assert.True(hasExceptionConfig);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var cancelledExit = await Application.Configure().RunConsoleHostAsync(workspace.Root, (_, _) => Task.FromResult(99), cancelled.Token);
        Assert.Equal(130, cancelledExit);

        using var midCancel = new CancellationTokenSource();
        var midCancelledExit = await Application.Configure().RunConsoleHostAsync(workspace.Root, async (_, ct) =>
        {
            await midCancel.CancelAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return CommandExitCodes.Success;
        }, midCancel.Token);
        Assert.Equal(130, midCancelledExit);

        var gracefulStopExit = await Application.Configure().RunConsoleHostAsync(workspace.Root, (services, ct) =>
        {
            services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().StopApplication();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(99);
        }, token);
        Assert.Equal(CommandExitCodes.Success, gracefulStopExit);

        // First Ctrl+C cancels gracefully; second Ctrl+C lets the OS terminate a hung process.
        using var cancelSource = new CancellationTokenSource();
        var interrupted = 0;
        Assert.True(ConsoleKernel.TryHandleCancelKeyPress(cancelSource, ref interrupted));
        Assert.True(cancelSource.IsCancellationRequested);
        Assert.False(ConsoleKernel.TryHandleCancelKeyPress(cancelSource, ref interrupted));

        // ConsoleKernel forwards input and cancellation token.
        var kernel = Application.Configure().CreateConsole(workspace.Root, source: false);
        using var kernelOut = new StringWriter(CultureInfo.InvariantCulture);
        using var kernelErr = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["list"], kernelOut, kernelErr, TextReader.Null, token));
        Assert.Empty(kernelErr.ToString());

        // HTTP Application registers ConsoleServiceProvider / ICommandDispatcher.
        await using var app = Application.Configure().CreateWeb(["--environment", "Testing"], root: workspace.Root);
        using var scope = app.Services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetService<ICommandDispatcher>());
    }

    private sealed class RecordingEventDispatcher : IEventDispatcher
    {
        public List<string> Log { get; } = [];

        public Task DispatchAsync(object value, CancellationToken cancellationToken)
        {
            if (value is CommandStarting starting)
                Log.Add($"start:{starting.Command}:{string.Join(',', starting.Arguments)}");
            else if (value is CommandFinished finished)
                Log.Add($"finish:{finished.Command}:{string.Join(',', finished.Arguments)}:{finished.ExitCode}");
            return Task.CompletedTask;
        }

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
    }

    [CommandSignature("app:status {--code=0 : Exit code}", "Return exit code", Aliases = ["status"])]
    private sealed class StatusConsoleCommand : ConsoleCommand
    {
        public override Task<int> ExecuteAsync(ConsoleContext context)
        {
            var code = int.TryParse(context.Option("code"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : CommandExitCodes.Success;
            context.Output.Warn(string.Create(CultureInfo.InvariantCulture, $"exiting {code}"));
            return Task.FromResult(code);
        }
    }

    [CommandSignature("app:isolated", "Slow isolated command")]
    private sealed class SlowIsolatableCommand(TaskCompletionSource? entered, TaskCompletionSource? gate) : ConsoleCommand, IIsolatableCommand
    {
        public string IsolationLockKey => "slow-isolated";

        public override async Task<int> ExecuteAsync(ConsoleContext context)
        {
            if (context.HasOption("isolated") && entered is not null && gate is not null && !entered.Task.IsCompleted)
            {
                entered.TrySetResult();
                await gate.Task.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            }
            context.Output.Line("ran");
            return CommandExitCodes.Success;
        }
    }

    [CommandSignature("app:fail-io", "Fails with IOException")]
    private sealed class FailingIoCommand : ConsoleCommand
    {
        public override Task<int> ExecuteAsync(ConsoleContext context) =>
            throw new IOException("disk full");
    }

    private sealed class MissingAttributeCommand : ICommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
