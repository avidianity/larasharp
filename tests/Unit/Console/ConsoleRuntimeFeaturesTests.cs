using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class ConsoleRuntimeFeaturesTests
{
    [Fact]
    public async Task ConsoleCommandReturnsCustomExitCodesAndDispatchesLifecycleEvents()
    {
        var registry = CommandRegistry.Create(Path.GetTempPath(), source: false);
        var events = new RecordingEventDispatcher();
        registry.UseEvents(events);
        registry.Register(new StatusConsoleCommand());

        var invalid = await registry.CallAsync("app:status", ["--code=2"], cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(invalid.Succeeded);
        Assert.Equal(CommandExitCodes.Invalid, invalid.ExitCode);
        Assert.Contains("[WARN] exiting 2", invalid.Output, StringComparison.Ordinal);
        Assert.Equal(["start:app:status:--code=2", "finish:app:status:2"], events.Log);

        using var directOut = new StringWriter(CultureInfo.InvariantCulture);
        await new StatusConsoleCommand().HandleAsync(new Arguments(), directOut, TestContext.Current.CancellationToken);
        Assert.Contains("[WARN] exiting 0", directOut.ToString(), StringComparison.Ordinal);

        Assert.Throws<ArgumentException>(() => registry.Register(new MissingAttributeCommand()));
    }

    [Fact]
    public async Task IsolatableCommandPreventsOverlappingExecutionAndReleasesLock()
    {
        var atomics = new MemoryAtomicStore(TimeProvider.System);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new SlowIsolatableCommand(entered, gate);
        var registry = CommandRegistry.Create(Path.GetTempPath(), source: false).UseAtomics(atomics);
        registry.Register(command);

        var firstTask = registry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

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

        var noStoreRegistry = CommandRegistry.Create(Path.GetTempPath(), source: false);
        noStoreRegistry.Register(new SlowIsolatableCommand(null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            noStoreRegistry.CallAsync("app:isolated", ["--isolated"], cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CommandDispatcherAndRunnerSupportAliasesIsolationEventsAndTypedCalls()
    {
        var services = new ServiceCollection();
        var atomics = new MemoryAtomicStore(TimeProvider.System);
        var events = new RecordingEventDispatcher();

        services.AddSingleton<IAtomicStore>(atomics);
        services.AddSingleton<IEventDispatcher>(events);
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
                "finish:app:status:2",
                "start:app:status:--code=0",
                "finish:app:status:0",
                "start:app:fail-io:",
            ],
            events.Log);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.CallAsync("app:missing", cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.CallAsync<MissingAttributeCommand>(cancellationToken: TestContext.Current.CancellationToken));

        var runner = scope.ServiceProvider.GetRequiredService<ConsoleCommandRunner>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteParsedAsync(
                new MissingAttributeCommand(),
                new ConsoleContext(new Arguments(), new(TextWriter.Null), new(TextReader.Null, TextWriter.Null, false)),
                TestContext.Current.CancellationToken));
    }

    private sealed class RecordingEventDispatcher : IEventDispatcher
    {
        public List<string> Log { get; } = [];

        public Task DispatchAsync(object value, CancellationToken cancellationToken)
        {
            if (value is CommandStarting starting)
                Log.Add($"start:{starting.Command}:{string.Join(',', starting.Arguments)}");
            else if (value is CommandFinished finished)
                Log.Add($"finish:{finished.Command}:{finished.ExitCode}");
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
