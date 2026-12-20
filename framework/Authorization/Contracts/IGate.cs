namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Laravel-style authorization gate supporting abilities, sync/async policies, hooks, and responses.</summary>
public interface IGate
{
    IGate ForActor(AccessActor actor);

    ValueTask<AuthorizationResponse> InspectAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<AuthorizationResponse> InspectAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> AllowsAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<bool> AllowsAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> DeniesAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<bool> DeniesAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> AnyAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default);
    ValueTask<bool> AnyAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<bool> NoneAsync(IEnumerable<string> abilities, CancellationToken cancellationToken = default);
    ValueTask<bool> NoneAsync<T>(IEnumerable<string> abilities, T resource, CancellationToken cancellationToken = default) where T : notnull;

    ValueTask<AuthorizationResponse> AuthorizeAsync(string ability, CancellationToken cancellationToken = default);
    ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, T resource, CancellationToken cancellationToken = default) where T : notnull;
}
