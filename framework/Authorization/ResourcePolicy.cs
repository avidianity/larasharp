using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Authorization;

/// <summary>
/// Base class for cohesive resource policies supporting <c>viewAny</c>, <c>view</c>, <c>create</c>,
/// <c>update</c>, <c>delete</c>, <c>restore</c>, <c>forceDelete</c>, custom abilities, and a per-policy <see cref="BeforeAsync"/> hook.
/// </summary>
public abstract class ResourcePolicy<T> : IResourcePolicy<T>
    where T : notnull
{
    /// <inheritdoc />
    public virtual bool AllowsGuests => false;

    /// <inheritdoc />
    public virtual ValueTask<AuthorizationResponse?> BeforeAsync(
        AccessActor actor,
        string ability,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes listing resources of type <typeparamref name="T"/> (<c>viewAny</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> ViewAnyAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes viewing a specific <typeparamref name="T"/> resource (<c>view</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> ViewAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes creating a new <typeparamref name="T"/> resource (<c>create</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> CreateAsync(AccessActor actor, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes updating a specific <typeparamref name="T"/> resource (<c>update</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> UpdateAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes deleting a specific <typeparamref name="T"/> resource (<c>delete</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> DeleteAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes restoring a soft-deleted <typeparamref name="T"/> resource (<c>restore</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> RestoreAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes permanently deleting a <typeparamref name="T"/> resource (<c>forceDelete</c>).</summary>
    public virtual ValueTask<AuthorizationResponse?> ForceDeleteAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes custom policy abilities beyond the standard CRUD resource actions.</summary>
    protected virtual ValueTask<AuthorizationResponse?> AuthorizeCustomAsync(
        AccessActor actor,
        string ability,
        T? resource,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    /// <summary>Authorizes type-level custom policy abilities when no resource instance is supplied.</summary>
    protected virtual ValueTask<AuthorizationResponse?> AuthorizeCustomTypeAsync(
        AccessActor actor,
        string ability,
        CancellationToken cancellationToken = default) =>
        typeof(T).IsValueType
            ? ValueTask.FromResult<AuthorizationResponse?>(null)
            : AuthorizeCustomAsync(actor, ability, default, cancellationToken);

    /// <inheritdoc />
    public ValueTask<AuthorizationResponse?> AuthorizeAsync(
        AccessActor actor,
        string ability,
        T? resource,
        CancellationToken cancellationToken = default) =>
        AuthorizeAsync(actor, ability, resource, hasResource: resource is not null, cancellationToken);

    internal ValueTask<AuthorizationResponse?> AuthorizeAsync(
        AccessActor actor,
        string ability,
        T? resource,
        bool hasResource,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);

        var hasInstance = hasResource && resource is not null;
        var normalized = NormalizeAbility(ability);
        return normalized switch
        {
            "viewany" => ViewAnyAsync(actor, cancellationToken),
            "create" => CreateAsync(actor, cancellationToken),
            "" => hasInstance
                ? AuthorizeCustomAsync(actor, ability, resource, cancellationToken)
                : AuthorizeCustomTypeAsync(actor, ability, cancellationToken),
            _ => hasInstance
                ? AuthorizeInstanceAsync(actor, normalized, resource!, cancellationToken)
                : ValueTask.FromResult<AuthorizationResponse?>(null),
        };
    }

    private ValueTask<AuthorizationResponse?> AuthorizeInstanceAsync(
        AccessActor actor,
        string normalized,
        T resource,
        CancellationToken cancellationToken) =>
        normalized switch
        {
            "view" => ViewAsync(actor, resource, cancellationToken),
            "update" => UpdateAsync(actor, resource, cancellationToken),
            "delete" => DeleteAsync(actor, resource, cancellationToken),
            "restore" => RestoreAsync(actor, resource, cancellationToken),
            _ => ForceDeleteAsync(actor, resource, cancellationToken),
        };

    /// <summary>Returns an allowed <see cref="AuthorizationResponse"/>.</summary>
    protected static AuthorizationResponse Allow(string? message = null, string? code = null) =>
        AuthorizationResponse.Allow(message, code);

    /// <summary>Returns a denied <see cref="AuthorizationResponse"/>.</summary>
    protected static AuthorizationResponse Deny(string? message = null, string? code = null, int? status = null) =>
        AuthorizationResponse.Deny(message, code, status);

    /// <summary>Returns a denied <see cref="AuthorizationResponse"/> with a custom HTTP status code.</summary>
    protected static AuthorizationResponse DenyWithStatus(int status, string? message = null, string? code = null) =>
        AuthorizationResponse.DenyWithStatus(status, message, code);

    /// <summary>Returns a denied <see cref="AuthorizationResponse"/> translated to HTTP 404 Not Found.</summary>
    protected static AuthorizationResponse DenyAsNotFound(string? message = null, string? code = null) =>
        AuthorizationResponse.DenyAsNotFound(message, code);

    private static string NormalizeAbility(string ability) =>
        ability.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant() switch
        {
            "VIEWANY" => "viewany",
            "CREATE" => "create",
            "VIEW" => "view",
            "UPDATE" => "update",
            "DELETE" => "delete",
            "RESTORE" => "restore",
            "FORCEDELETE" => "forcedelete",
            _ => string.Empty,
        };
}
