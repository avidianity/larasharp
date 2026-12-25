using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Marks a domain event for real-time broadcasting to one or more channels.</summary>
/// <remarks>Trimming keeps the public properties of every event, because they are the payload without <see cref="BroadcastWith"/>.</remarks>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
public interface IShouldBroadcast
{
    /// <summary>Returns the channels this event broadcasts to.</summary>
    IReadOnlyList<Channel> BroadcastOn();

    /// <summary>Returns a custom broadcast event name, or null to use the event type name.</summary>
    string? BroadcastAs() => null;

    /// <summary>Returns an explicit broadcast payload, or null to serialize public properties.</summary>
    IReadOnlyDictionary<string, object?>? BroadcastWith() => null;

    /// <summary>Returns false to skip broadcasting this event instance.</summary>
    bool BroadcastWhen() => true;

    /// <summary>Returns the broadcast connection name override, or null for the default connection.</summary>
    string? BroadcastConnection() => null;

    /// <summary>Returns the queue name override for queued broadcasts, or null for the default queue.</summary>
    string? BroadcastQueue() => null;

    /// <summary>Returns true to exclude the current request's socket ID from receiving this broadcast.</summary>
    bool DontBroadcastToCurrentUser() => false;
}
