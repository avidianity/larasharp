using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console;

/// <summary>Built-in Larasharp console kernel combining framework commands, code generators, and application commands.</summary>
public sealed class ConsoleKernel
{
    private readonly CommandRegistry line;

    public ConsoleKernel(ApplicationDefinition definition, string root, bool source = true)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        line = CommandRegistry.Create(root, source);
        var handlers = new HostCommands(definition, root);
        RuntimeCommands.Register(line, definition, root, source);
        if (source)
            RegisterHost("contract:generate {file?}", ContractCommand.Generate, handlers.Generate);
        RegisterHost("contract:check {--snapshot=} {--released=}", ContractCommand.Check, handlers.Check);
        RegisterHost("route:list {--method=} {--path=} {--json}", "route:list", handlers.RouteList);
        RegisterHost("serve {--urls=}", "serve", handlers.Serve);

        void RegisterHost(string signature, string name, Func<ConsoleContext, Task<int>> handle) =>
            line.Register(signature, CommandRegistry.Message(name), context =>
                CommandFailure.RunAsync(() => handle(context), context.CancellationToken));
    }

    public Task<int> RunAsync(string[] args, TextWriter output, TextWriter error) =>
        RunAsync(args, output, error, input: null, CancellationToken.None);

    public Task<int> RunAsync(
        string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken cancellationToken = default) =>
        line.RunAsync(args, output, error, input, cancellationToken);

    public static bool TryHandleCancelKeyPress(CancellationTokenSource cancellation, ref int interrupted)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        if (Interlocked.Exchange(ref interrupted, 1) != 0)
            return false;
        cancellation.Cancel();
        return true;
    }

    internal static async Task<int> ExecuteEntryPointAsync(
        ApplicationDefinition definition,
        string[] args,
        string? workingDirectory,
        TextWriter? output,
        TextWriter? error,
        TextReader? input,
        CancellationToken cancellationToken)
    {
        var root = ProjectRoot.Find(workingDirectory ?? Directory.GetCurrentDirectory());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var interrupted = 0;
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            if (TryHandleCancelKeyPress(cancellation, ref interrupted))
                eventArgs.Cancel = true;
        };
        System.Console.CancelKeyPress += onCancel;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            var resolvedInput = input ?? (System.Console.IsInputRedirected ? null : System.Console.In);
            var exitCode = await new ConsoleKernel(definition, root, ProjectRoot.IsSource(root))
                .RunAsync(args, output ?? System.Console.Out, error ?? System.Console.Error, resolvedInput, cancellation.Token)
                .ConfigureAwait(false);
            return Volatile.Read(ref interrupted) != 0 && exitCode == CommandExitCodes.Success
                ? CommandExitCodes.Interrupted
                : exitCode;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return CommandExitCodes.Interrupted;
        }
        finally
        {
            System.Console.CancelKeyPress -= onCancel;
        }
    }
}
