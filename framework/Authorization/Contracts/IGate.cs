namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Laravel 13 authorization gate supporting abilities, sync/async/resource policies, guest checks, hooks, inline checks, and responses.</summary>
public interface IGate
{
    /// <summary>The current actor (or <see cref="GuestActor.Instance"/> for unauthenticated callers).</summary>
    AccessActor Actor { get; }

    /// <summary>Returns a gate scoped to <paramref name="actor"/> (null evaluates as <see cref="GuestActor.Instance"/>).</summary>
    IGate ForActor(AccessActor? actor);

    ValueTask<AuthorizationResponse> InspectAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<AuthorizationResponse> InspectAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<AuthorizationResponse> InspectAsync<T>(string ability, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> AllowsAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<bool> AllowsAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<bool> AllowsAsync<T>(string ability, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> DeniesAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<bool> DeniesAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<bool> DeniesAsync<T>(string ability, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> AnyAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default);
    ValueTask<bool> AnyAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<bool> AnyAsync<T>(IEnumerable<string> abilities, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> NoneAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default);
    ValueTask<bool> NoneAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<bool> NoneAsync<T>(IEnumerable<string> abilities, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> CheckAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default);
    ValueTask<bool> CheckAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<bool> CheckAsync<T>(IEnumerable<string> abilities, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<AuthorizationResponse> AuthorizeAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;
    ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, CancellationToken cancellationToken = default) where T : notnull;

    AuthorizationResponse AllowIf(bool condition, string? message = null, string? code = null, int? status = null);
    ValueTask<AuthorizationResponse> AllowIfAsync(
        Func<AccessActor, CancellationToken, ValueTask<bool>> predicate,
        string? message = null,
        string? code = null,
        int? status = null,
        CancellationToken cancellationToken = default);

    AuthorizationResponse DenyIf(bool condition, string? message = null, string? code = null, int? status = null);
    ValueTask<AuthorizationResponse> DenyIfAsync(
        Func<AccessActor, CancellationToken, ValueTask<bool>> predicate,
        string? message = null,
        string? code = null,
        int? status = null,
        CancellationToken cancellationToken = default);

    bool HasAbility(string ability);
    bool HasPolicy<T>(string? ability = null) where T : notnull;
}
