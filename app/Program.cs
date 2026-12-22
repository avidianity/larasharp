using Larasharp.App.Console;
using Larasharp.Framework.Console;

var root = ProjectRoot.Find(Directory.GetCurrentDirectory());
using var cancellation = new CancellationTokenSource();
var interrupted = 0;
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    if (ConsoleKernel.TryHandleCancelKeyPress(cancellation, ref interrupted))
        eventArgs.Cancel = true;
};
Console.CancelKeyPress += onCancel;
try
{
    var input = Console.IsInputRedirected ? null : Console.In;
    var exitCode = await new ConsoleKernel(root, ProjectRoot.IsSource(root))
        .RunAsync(args, Console.Out, Console.Error, input, cancellation.Token)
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
    Console.CancelKeyPress -= onCancel;
}
