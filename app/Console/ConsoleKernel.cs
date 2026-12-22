using Larasharp.App.Console.Commands;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console;

internal sealed class ConsoleKernel
{
    private readonly CommandRegistry line;

    internal ConsoleKernel(string root, bool source = true)
    {
        line = CommandRegistry.Create(root, source);
        var handlers = new HostCommands(root);
        RuntimeCommands.Register(line, root, source);
        if (source)
            line.Register("contract:generate {file?}", CommandRegistry.Message(ContractCommand.Generate), handlers.Generate);
        line.Register("contract:check {--snapshot=} {--released=}", CommandRegistry.Message(ContractCommand.Check), handlers.Check);
        line.Register("serve {--urls=}", CommandRegistry.Message("serve"), handlers.Serve);
    }

    internal Task<int> RunAsync(string[] args, TextWriter output, TextWriter error) =>
        RunAsync(args, output, error, input: null, CancellationToken.None);

    internal Task<int> RunAsync(
        string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken cancellationToken = default) =>
        line.RunAsync(args, output, error, input, cancellationToken);

    internal static bool TryHandleCancelKeyPress(CancellationTokenSource cancellation, ref int interrupted)
    {
        if (Interlocked.Exchange(ref interrupted, 1) != 0)
            return false;
        cancellation.Cancel();
        return true;
    }
}
