using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Logs broadcast events without sending them over a network transport.</summary>
public sealed partial class LogBroadcastDriver : IBroadcastDriver
{
    private readonly IServiceScopeFactory? scopes;
    private readonly ILogger<LogBroadcastDriver>? directLogger;
    private readonly IBroadcastEncrypter? encrypter;

    public LogBroadcastDriver(IServiceScopeFactory scopes, IBroadcastEncrypter? encrypter = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        this.scopes = scopes;
        this.encrypter = encrypter;
    }

    public LogBroadcastDriver(ILogger<LogBroadcastDriver> logger, IBroadcastEncrypter? encrypter = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        directLogger = logger;
        this.encrypter = encrypter;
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
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        BroadcastDelivery.RequireEncrypter(channels, encrypter);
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
