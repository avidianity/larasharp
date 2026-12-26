namespace Larasharp.Framework.Tenancy.Databases.Moves;

/// <summary>One move of a tenant database.</summary>
/// <param name="Id">The id of the move. A new attempt needs a new id.</param>
/// <param name="Source">The database that the tenant uses now.</param>
/// <param name="Target">The copy. Its name must be unique to this move.</param>
internal sealed record TenantDatabaseMove(Guid Id, TenantDatabase Source, TenantDatabase Target)
{
    /// <summary>
    /// Gets the name of the copy while it is not complete. The name belongs to this move alone, so a later step may delete it.
    /// A database with the name of <see cref="Target"/> is therefore always complete.
    /// </summary>
    internal string WorkName => $"larasharp_copy_{Id:N}";

    /// <summary>Gets the name that the source gets just before it is deleted.</summary>
    internal string DroppedSourceName => $"larasharp_drop_{Id:N}_source";

    /// <summary>Gets the name that a complete copy gets just before it is deleted.</summary>
    internal string DroppedCopyName => $"larasharp_drop_{Id:N}_copy";
}
