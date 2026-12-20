using Larasharp.App.Bootstrap;
using Larasharp.Framework.OpenApi;

namespace Larasharp.App.Console.Commands;

/// <summary>
/// The contract commands for the command line.
/// <c>contract:generate [file]</c> writes the snapshot from the production routes.
/// <c>contract:check [--snapshot file] [--released file]</c> fails on a stale snapshot, an unbounded input,
/// or a breaking change from the released contract.
/// </summary>
internal static class ContractCommand
{
    public const string Generate = ContractConsole.Generate;
    public const string Check = ContractConsole.Check;

    /// <summary>Runs a contract command against the production host and returns the exit code.</summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var app = Application.CreateContract();
        await using (app.ConfigureAwait(false))
        {
            return await ContractConsole.RunAsync(app.Services, [.. arguments], output, error, cancellationToken).ConfigureAwait(false);
        }
    }
}
