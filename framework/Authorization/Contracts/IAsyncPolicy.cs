namespace Larasharp.Framework.Authorization.Contracts;

/// <summary>Asynchronous resource policy returning a structured <see cref="AuthorizationResponse"/>.</summary>
public interface IAsyncPolicy<in T>
{
    /// <summary>When true, unauthenticated <see cref="GuestActor"/> callers may invoke this policy.</summary>
    bool AllowsGuests => false;

    ValueTask<AuthorizationResponse> AuthorizeAsync(AccessActor actor, T resource, CancellationToken cancellationToken = default);
}
