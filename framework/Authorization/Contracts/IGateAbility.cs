namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Resource-less authorization ability evaluated for an <see cref="AccessActor"/>.</summary>
public interface IGateAbility
{
    /// <summary>When true, unauthenticated <see cref="GuestActor"/> callers may invoke this ability.</summary>
    bool AllowsGuests => false;

    ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, CancellationToken cancellationToken = default);
}
