using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.Framework.Broadcasting.Server;

internal sealed partial class BroadcastBackplaneCoordinator(
    IBroadcastBackplane? backplane,
    Func<BroadcastBackplaneMessage, Task> onMessage,
    ILogger? logger) : IAsyncDisposable
{
    private readonly string nodeId = Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim subscriptionLock = new(1, 1);
    private IAsyncDisposable? subscription;
    private int disposed;

    internal async Task StartAsync(CancellationToken cancellationToken)
    {
        if (backplane is null || Volatile.Read(ref subscription) is not null || Volatile.Read(ref disposed) != 0)
            return;

        await subscriptionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (subscription is not null || Volatile.Read(ref disposed) != 0)
                return;
            subscription = await backplane.SubscribeAsync(HandleIncomingAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (logger is not null)
                BackplaneSubscribeFailed(logger, error);
        }
        finally
        {
            subscriptionLock.Release();
        }
    }

    internal async Task PublishAsync(
        IReadOnlyList<string> channels,
        string eventName,
        string dataJson,
        string? socketId,
        CancellationToken cancellationToken)
    {
        if (backplane is null || Volatile.Read(ref disposed) != 0)
            return;

        await StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var envelope = new BroadcastBackplaneMessage(nodeId, [.. channels], eventName, dataJson, socketId);
            await backplane.PublishAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (logger is not null)
                BackplanePublishFailed(logger, eventName, error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        await subscriptionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (subscription is not null)
            {
                await subscription.DisposeAsync().ConfigureAwait(false);
                subscription = null;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (logger is not null)
                BackplaneUnsubscribeFailed(logger, error);
        }
        finally
        {
            subscriptionLock.Release();
            subscriptionLock.Dispose();
        }
    }

    private Task HandleIncomingAsync(BroadcastBackplaneMessage message) =>
        string.Equals(message.OriginNodeId, nodeId, StringComparison.Ordinal)
            ? Task.CompletedTask
            : onMessage(message);

    internal static void LogMessageHandlingFailed(ILogger? logger, string socketId, Exception error)
    {
        if (logger is not null)
            MessageHandlingFailed(logger, socketId, error);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to subscribe to broadcast backplane; will retry on subsequent operations.")]
    private static partial void BackplaneSubscribeFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to unsubscribe from broadcast backplane during shutdown.")]
    private static partial void BackplaneUnsubscribeFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to publish broadcast event [{EventName}] to backplane.")]
    private static partial void BackplanePublishFailed(ILogger logger, string eventName, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to handle WebSocket frame for socket [{SocketId}].")]
    private static partial void MessageHandlingFailed(ILogger logger, string socketId, Exception error);
}
