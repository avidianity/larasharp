namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>The values of <c>framework.tenant_moves.state</c> that decide how a move continues.</summary>
internal static class MoveState
{
    /// <summary>The tenant is closed, and the old cell ends its work.</summary>
    internal const string Closing = "closing";

    /// <summary>The tenant belongs to the new cell, and there is no way back in this move.</summary>
    internal const string Switched = "switched";

    /// <summary>The new cell serves the tenant.</summary>
    internal const string Done = "done";
}
