namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Sends events to one backend and answers channel authorizations.</summary>
public interface IBroadcastDriver
{
    /// <summary>Gets the driver name.</summary>
    string Name { get; }

    /// <summary>Sends the data of every delivery in <see cref="BroadcastMessage.Deliveries"/> to its channels.</summary>
    /// <remarks>The data of encrypted channels is already encrypted. Send it unchanged.</remarks>
    Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default);

    /// <summary>Answers a subscription that the application already allowed.</summary>
    /// <remarks>Clients of an encrypted channel need its key in <see cref="BroadcastAuthResult.SharedSecret"/>.</remarks>
    Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default);
}
