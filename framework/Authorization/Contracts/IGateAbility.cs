namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Resource-less authorization ability evaluated for an <see cref="AccessActor"/>.</summary>
public interface IGateAbility
{
    ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, CancellationToken cancellationToken = default);
}
