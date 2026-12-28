using Larasharp.Framework.Foundation.Isolation;
using System.Collections.Concurrent;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Closes the sockets of an isolation scope that the application no longer serves.</summary>
internal sealed partial class BroadcastScopeMonitor(
    IScopeStates? scopes,
    ConcurrentDictionary<string, BroadcastClientConnection> clients,
    TimeProvider timeProvider,
    ILogger? logger,
    CancellationToken stopping)
{
    private readonly Lock gate = new();
    private Task loop = Task.CompletedTask;
    private bool started;

    /// <summary>Gets the running checks, which end when the hub stops.</summary>
    internal Task Completion
    {
        get
        {
            lock (gate)
                return loop;
        }
    }

    /// <summary>Starts the checks with the first socket that has a scope.</summary>
    internal void Watch(BroadcastClientConnection client)
    {
        if (scopes is null || client.IsolationScope is null)
            return;
        lock (gate)
        {
            if (started || stopping.IsCancellationRequested)
                return;
            started = true;
            loop = DetachedFlow.Run(() => RunAsync(scopes));
        }
    }

    private async Task RunAsync(IScopeStates source)
    {
        try
        {
            while (true)
            {
                await Task.Delay(source.CheckInterval, timeProvider, stopping).ConfigureAwait(false);
                await CheckAsync(source).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The hub stopped.
        }
    }

    private async Task CheckAsync(IScopeStates source)
    {
        if (!clients.Values.Any(static client => client.IsolationScope is not null))
            return;
        try
        {
            var stateOf = await source.ReadAsync(stopping).ConfigureAwait(false);
            foreach (var client in clients.Values)
            {
                if (client.IsolationScope is { } scope && stateOf(scope) is var state and not ScopeState.Open)
                {
                    var (status, reason) = BroadcastScopeRefusal.CloseOf(state);
                    client.NotifyScopeLost(status, reason);
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException && !stopping.IsCancellationRequested)
        {
            if (logger is not null)
                CheckFailed(logger, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to check which isolation scopes are still served; their WebSocket connections stay open until the next check.")]
    private static partial void CheckFailed(ILogger logger, Exception error);
}
