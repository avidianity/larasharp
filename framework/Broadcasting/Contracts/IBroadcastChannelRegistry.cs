using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Registers channel authorization patterns with <c>{param}</c> wildcards and matches channel names.</summary>
public interface IBroadcastChannelRegistry
{
    /// <summary>Registers an asynchronous authorization callback for a channel pattern.</summary>
    void Channel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> authorizer);

    /// <summary>Registers a synchronous boolean authorization callback for a private channel pattern.</summary>
    void Channel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, bool> authorizer);

    /// <summary>Registers a typed <see cref="IBroadcastChannel"/> handler for a channel pattern.</summary>
    void Channel<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TChannel>(string pattern) where TChannel : class, IBroadcastChannel;

    /// <summary>Attempts to match a channel name against registered patterns.</summary>
    bool TryMatch(string channelName, out BroadcastChannelMatch match);
}
