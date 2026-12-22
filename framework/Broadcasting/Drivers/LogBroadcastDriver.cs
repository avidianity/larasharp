using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Logs broadcast events without sending them over a network transport.</summary>
public sealed partial class LogBroadcastDriver : IBroadcastDriver
{
    private readonly IServiceScopeFactory? scopes;
    private readonly ILogger<LogBroadcastDriver>? directLogger;

    public LogBroadcastDriver(IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        this.scopes = scopes;
    }

    public LogBroadcastDriver(ILogger<LogBroadcastDriver> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        directLogger = logger;
    }

    /// <inheritdoc />
    public string Name => "log";

    /// <inheritdoc />
    public async Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();

        var joinedChannels = string.Join(", ", channels);
        if (directLogger is not null)
        {
            Logged(directLogger, eventName, joinedChannels, socketId ?? "");
            return;
        }

        var scope = scopes!.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var provider = scope.ServiceProvider;
        if (provider.GetService<IStructuredLog>() is { } structured)
        {
            await structured.InfoAsync($"broadcast.logged event={eventName} channels={joinedChannels}", cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        if (provider.GetService<ILogger<LogBroadcastDriver>>() is { } logger)
        {
            Logged(logger, eventName, joinedChannels, socketId ?? "");
            return;
        }
        throw new InvalidOperationException("No logger is registered for LogBroadcastDriver.");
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Broadcast [{EventName}] on [{Channels}] (socket={SocketId})")]
    private static partial void Logged(ILogger logger, string eventName, string channels, string socketId);
}
