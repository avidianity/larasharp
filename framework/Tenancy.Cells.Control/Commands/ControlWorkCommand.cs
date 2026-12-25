using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("control:work", "Run waiting operations, and continue the ones of a control process that died.")]
internal sealed class ControlWorkCommand(ControlDatabase central, OperationWorker worker, TimeProvider time) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        string? problem = null;
        try
        {
            while (true)
            {
                var hasWorked = false;
                try
                {
                    hasWorked = await worker.TryRunNextAsync(context.Output, context.CancellationToken).ConfigureAwait(false);
                    problem = null;
                }
                catch (Exception error) when (Central.Explain(error) is { } reason)
                {
                    // The central database can come back, and nobody watches this process. One line for each problem is enough.
                    if (reason != problem)
                        context.Output.Error($"{reason} This process tries again every second.");
                    problem = reason;
                }

                if (!hasWorked)
                    await Task.Delay(OperationWorker.Pause, time, context.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            return CommandExitCodes.Success;
        }
    }
}
