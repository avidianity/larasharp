using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Dispatches broadcasts, authorizes private and presence channels, and tracks the current socket ID.</summary>
public interface IBroadcaster
{
    /// <summary>Broadcasts a raw event payload to one or more channel names.</summary>
    Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        string? connection = null,
        CancellationToken cancellationToken = default);

    /// <summary>Broadcasts a raw event payload while retaining the originating CLR event type name.</summary>
    Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId,
        string? connection,
        string? eventTypeName,
        CancellationToken cancellationToken = default) =>
        BroadcastAsync(channels, eventName, payload, socketId, connection, cancellationToken);

    /// <summary>Broadcasts an <see cref="IShouldBroadcast"/> event using its channels, event name, and payload.</summary>
    Task BroadcastEventAsync(
        IShouldBroadcast broadcastEvent,
        string? socketId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Authorizes a user to subscribe to a private or presence channel and signs the response.</summary>
    Task<BroadcastAuthResult> AuthorizeAsync(
        ClaimsPrincipal? user,
        string channelName,
        string socketId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the channel authorization registry.</summary>
    IBroadcastChannelRegistry Channels { get; }

    /// <summary>Registers an asynchronous channel authorization callback.</summary>
    void RegisterChannel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, CancellationToken, Task<object?>> authorizer) =>
        Channels.Channel(pattern, authorizer);

    /// <summary>Registers a synchronous boolean channel authorization callback.</summary>
    void RegisterChannel(
        string pattern,
        Func<ClaimsPrincipal, IReadOnlyDictionary<string, string>, bool> authorizer) =>
        Channels.Channel(pattern, authorizer);

    /// <summary>Registers a typed <see cref="IBroadcastChannel"/> handler.</summary>
    void RegisterChannel<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TChannel>(string pattern) where TChannel : class, IBroadcastChannel =>
        Channels.Channel<TChannel>(pattern);

    /// <summary>Returns the default or named broadcast driver.</summary>
    IBroadcastDriver Connection(string? name = null);

    /// <summary>Gets the ambient socket ID for the current asynchronous context, if any.</summary>
    string? GetCurrentSocketId();

    /// <summary>Sets the ambient socket ID for the current asynchronous context and returns a scope that restores the prior value.</summary>
    IDisposable SetCurrentSocketId(string? socketId);
}
