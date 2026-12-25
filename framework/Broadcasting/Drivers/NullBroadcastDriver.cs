using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>No-op broadcast driver used when broadcasting is disabled.</summary>
public sealed class NullBroadcastDriver : ILocalBroadcastDriver
{
    /// <inheritdoc />
    public string Name => "null";

    /// <inheritdoc />
    public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(socketId);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BroadcastAuthResult.Allowed(string.Empty, BroadcastSigning.SerializeChannelData(channelData)));
    }
}
