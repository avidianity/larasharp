using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>What a normal move and a way back do differently. Each step can run again after a kill.</summary>
internal abstract class MoveRoute
{
    /// <summary>Checks everything while the tenant still works, and changes nothing.</summary>
    /// <returns>The move of this attempt, with a new ID and a new name for a copy.</returns>
    /// <exception cref="TenancyException">The tenant cannot move.</exception>
    internal abstract Task<MoveRow> CheckAsync(MoveTenantInput input, OperationRun run, CancellationToken cancellationToken);

    /// <summary>Closes the database of the tenant, and makes the other one ready. The tenant has no running work.</summary>
    internal abstract Task PrepareAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken);

    /// <summary>Opens the source again. The caller has read that the tenant is not switched.</summary>
    internal abstract Task UndoAsync(MoveRow move, CancellationToken cancellationToken);

    /// <summary>Lets the new cell into its database, directly after the switch.</summary>
    internal abstract Task TakeAsync(MoveRow move, MoveTenantInput input, OperationRun run, CancellationToken cancellationToken);

    /// <summary>Ends the move when the tenant already works in its new cell.</summary>
    internal abstract Task CleanAsync(MoveRow move, OperationRun run, CancellationToken cancellationToken);
}
