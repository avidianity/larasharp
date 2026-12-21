namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Cohesive Laravel-style resource policy handling class-level and instance-level abilities with a per-policy before hook.</summary>
public interface IResourcePolicy<in T>
{
    /// <summary>When true, unauthenticated <see cref="GuestActor"/> callers may invoke this policy.</summary>
    bool AllowsGuests => false;

    /// <summary>Runs before any ability method on this policy; returning a non-null response short-circuits evaluation.</summary>
    ValueTask<AuthorizationResponse?> BeforeAsync(AccessActor actor, string ability, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Evaluates <paramref name="ability"/> for <paramref name="resource"/> (null for class-level abilities such as <c>create</c> or <c>viewAny</c>).</summary>
    ValueTask<AuthorizationResponse?> AuthorizeAsync(AccessActor actor, string ability, T? resource, CancellationToken cancellationToken = default);
}
