namespace Larasharp.Framework.Testing.Leaks;

/// <summary>One use of a store by the work of a tenant.</summary>
/// <param name="Store">The name of the store for the message.</param>
/// <param name="Key">The key, path, job or channel as the application names it.</param>
/// <param name="Location">The full key, which is equal for two tenants only when they share the value.</param>
/// <param name="Scope">The encoded isolation scope that owns the value, or null for a value without a tenant.</param>
/// <param name="IsWrite">Whether the use changed the store.</param>
/// <param name="Content">The text of the value.</param>
internal sealed record LeakAccess(string Store, string Key, string Location, string? Scope, bool IsWrite, string Content)
{
    /// <summary>Gets a value indicating whether the value always belongs to a tenant, so a missing scope is an error by itself.</summary>
    public bool NeedsTenant { get; init; }
}
