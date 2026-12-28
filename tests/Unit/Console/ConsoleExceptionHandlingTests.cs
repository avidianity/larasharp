using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Core;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class ConsoleExceptionHandlingTests
{
    [Fact]
    public async Task CommandRegistryReportsHandledAndUnhandledFailuresPreservingExitCodes()
    {
        using var workspace = new TempWorkspace();
        var reported = new List<Exception>();
        var config = new ExceptionConfiguration();
        config.Report<Exception>(ex => reported.Add(ex)).Stop();
        var handler = new ExceptionHandler(config);

        var registry = CommandRegistry.Create(workspace.Root, source: false).UseExceptionHandler(handler);
        registry.Register("fail:io", "Throws IOException", (_, _) => throw new IOException("disk full"));
        registry.Register("fail:unhandled", "Throws InvalidOperationException", (_, _) => throw new InvalidOperationException("unexpected"));
        registry.Register("fail:cancel", "Cancels", context => throw new OperationCanceledException(context.CancellationToken));

        var token = TestContext.Current.CancellationToken;
        var ioResult = await registry.CallAsync("fail:io", cancellationToken: token);
        Assert.Equal(CommandExitCodes.Failure, ioResult.ExitCode);
        Assert.Contains("disk full", ioResult.Error, StringComparison.Ordinal);
        Assert.Single(reported);
        Assert.IsType<IOException>(reported[0]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.CallAsync("fail:unhandled", cancellationToken: token));
        Assert.Single(reported);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => registry.CallAsync("fail:cancel", cancellationToken: cancelled.Token));
        Assert.Single(reported);

        Assert.Throws<ArgumentNullException>(() => registry.UseExceptionHandler(null!));
    }

    [Fact]
    public async Task ConsoleCommandRunnerReportsFailuresFromDirectAndDiHandlersWithoutDuplication()
    {
        var reported = new List<Exception>();
        var config = new ExceptionConfiguration();
        config.Report<Exception>(ex => reported.Add(ex)).Stop();
        var handler = new ExceptionHandler(config);

        var services = new ServiceCollection();
        services.AddSingleton<IApplicationExceptionHandler>(handler);
        services.AddScoped<FailingCommand>();
        services.AddScoped(provider => new NestedCommand(provider.GetRequiredService<ConsoleCommandRunner>()));
        var runner = new ConsoleCommandRunner([typeof(FailingCommand), typeof(NestedCommand)]);
        services.AddSingleton(runner);
        using var provider = services.BuildServiceProvider();

        var token = TestContext.Current.CancellationToken;

        var callResult = await runner.CallAsync("app:nested", ["--mode=io"], provider, cancellationToken: token);
        Assert.Equal(CommandExitCodes.Failure, callResult.ExitCode);
        Assert.Contains("io-failure", callResult.Error, StringComparison.Ordinal);
        Assert.Single(reported);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ScheduledCommandRunner().RunAsync("app:fail", ["--mode=boom"], provider, token));
        Assert.Single(reported);

        var parseFailure = await runner.CallAsync("app:fail", ["--unknown"], provider, cancellationToken: token);
        Assert.Equal(CommandExitCodes.Failure, parseFailure.ExitCode);
        Assert.Equal(2, reported.Count);

        var explicitReported = new List<Exception>();
        var explicitConfig = new ExceptionConfiguration();
        explicitConfig.Report<Exception>(ex => explicitReported.Add(ex)).Stop();
        runner.UseExceptionHandler(new ExceptionHandler(explicitConfig));

        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteAsync("missing:cmd", [], provider, output, error, cancellationToken: token));
        Assert.Empty(explicitReported);
        await runner.CallAsync("app:fail", ["--mode=io"], provider, cancellationToken: token);
        Assert.Single(explicitReported);

        Assert.Throws<ArgumentNullException>(() => runner.UseExceptionHandler(null!));
    }

    [CommandSignature("app:nested {--mode=io}", "Calls another command.")]
    private sealed class NestedCommand(ConsoleCommandRunner runner) : ConsoleCommand
    {
        public override Task<int> ExecuteAsync(ConsoleContext context) =>
            runner.ExecuteAsync("app:fail", context.RawArguments, context.Services!, context.Output.Writer, context.Output.ErrorWriter,
                cancellationToken: context.CancellationToken);
    }

    [CommandSignature("app:fail {--mode=boom}", "Fails in test modes.")]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via DI in tests.")]
    private sealed class FailingCommand : ConsoleCommand
    {
        public override Task<int> ExecuteAsync(ConsoleContext context)
        {
            if (context.Arguments.Get("mode") == "io")
                throw new IOException("io-failure");
            throw new InvalidOperationException("boom-failure");
        }
    }
}
