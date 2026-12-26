using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Work that closes nothing, because the cell has no tenants, or keeps those that it has.</summary>
internal static class IdleCell
{
    /// <summary>Turns every known failure, such as a server that died, into one that keeps no other operation back. The same command finishes the work later.</summary>
    /// <exception cref="NothingLeftClosedException">The work failed.</exception>
    internal static async Task RunAsync(ControlDatabase central, Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception error) when (central.Explain(error) is { } reason)
        {
            throw new NothingLeftClosedException(reason);
        }
    }
}
