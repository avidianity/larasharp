using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Moves;
using Larasharp.Framework.Tenancy.Servers;
using Larasharp.Framework.Tenancy.Tenants;
using System.Runtime.InteropServices;

namespace Larasharp.Framework.Tenancy;

/// <summary>The command line tool that creates cells and moves tenants. It runs in its own project, next to the application.</summary>
public static class CellControl
{
    /// <summary>Gets the parts of the tool. Each part registers its own services and commands.</summary>
    private static IReadOnlyList<IServiceProviderModule> Parts =>
    [
        new OperationsPart(),
        new CellsPart(),
        new DatabasesPart(),
        new TenantsPart(),
        new ServersPart(),
        new DeploysPart(),
        new MovesPart(),
    ];

    /// <summary>Runs one command, and returns the exit code of the process. A stop signal ends the command in an orderly way.</summary>
    /// <param name="args">The name of the command and its arguments.</param>
    /// <param name="cancellationToken">Stops the command.</param>
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
        return await RunAsync(
            args, Directory.GetCurrentDirectory(), Parts, System.Console.Out, System.Console.Error, stop.Token).ConfigureAwait(false);

        // The second signal ends the process at once, because the first one did not help.
        void Stop(PosixSignalContext signal)
        {
            signal.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        }
    }

    internal static async Task<int> RunAsync(
        string[] args,
        string root,
        IReadOnlyList<IServiceProviderModule> parts,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        try
        {
            return await new ControlCommands(root, parts).CreateRegistry()
                .RunAsync(args, output, error, input: null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CommandExitCodes.Interrupted;
        }
    }
}
