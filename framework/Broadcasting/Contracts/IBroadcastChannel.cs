using System.Security.Claims;

namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Typed channel authorization handler invoked when a user subscribes to a private or presence channel.</summary>
public interface IBroadcastChannel
{
    /// <summary>
    /// Authorizes <paramref name="user"/> to join a channel with extracted route <paramref name="parameters"/>.
    /// Return <c>true</c> for private channels, a user info object for presence channels, or <c>false</c>/<c>null</c> to deny.
    /// </summary>
    Task<object?> JoinAsync(
        ClaimsPrincipal user,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken = default);
}
