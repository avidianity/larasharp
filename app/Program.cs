using Larasharp.App.Console;
using Larasharp.Framework.Console;

var root = ProjectRoot.Find(Directory.GetCurrentDirectory());
using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    if (!cancellation.IsCancellationRequested)
        cancellation.Cancel();
};
Console.CancelKeyPress += onCancel;
try
{
    var input = Console.IsInputRedirected ? null : Console.In;
    return await new ConsoleKernel(root, ProjectRoot.IsSource(root))
        .RunAsync(args, Console.Out, Console.Error, input, cancellation.Token)
        .ConfigureAwait(false);
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    return CommandExitCodes.Success;
}
finally
{
    Console.CancelKeyPress -= onCancel;
}
