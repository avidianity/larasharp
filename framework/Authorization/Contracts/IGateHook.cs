namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Global pre- and post-authorization hook (such as super-admin bypass or audit override).</summary>
public interface IGateHook
{
    ValueTask<AuthorizationResponse?> BeforeAsync(
        AccessActor actor,
        string ability,
        object? resource,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);

    ValueTask<AuthorizationResponse?> AfterAsync(
        AccessActor actor,
        string ability,
        object? resource,
        AuthorizationResponse response,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AuthorizationResponse?>(null);
}
