using Larasharp.Framework.Queue.Attributes;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Queue;

internal sealed class QueueRouter
{
    private readonly ConcurrentDictionary<Type, QueueRoute> routes = new();
    private readonly ConcurrentDictionary<string, QueueForward> forwards = new(StringComparer.Ordinal);

    public void Route(Type jobType, string? connection, string? queue)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        if (!typeof(Job).IsAssignableFrom(jobType))
            throw new ArgumentException($"Type {jobType} must inherit from {nameof(Job)}.", nameof(jobType));
        if (connection is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        if (queue is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        routes[jobType] = new QueueRoute(connection, queue);
    }

    public void Forward(string fromQueue, string toQueue, string? toConnection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fromQueue);
        ArgumentException.ThrowIfNullOrWhiteSpace(toQueue);
        if (toConnection is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(toConnection);
        if (string.Equals(fromQueue, toQueue, StringComparison.Ordinal) && toConnection is null)
            throw new ArgumentException("A queue cannot forward to itself on the same connection.", nameof(toQueue));
        forwards[fromQueue] = new QueueForward(toQueue, toConnection);
    }

    public (QueueConnection Connection, string Queue) ResolveTarget(
        Job job, DispatchOptions options, Func<string?, QueueConnection> resolveConnection)
    {
        ArgumentNullException.ThrowIfNull(job);
        var meta = JobMetadata.For(job.GetType());
        routes.TryGetValue(job.GetType(), out var route);
        var connection = resolveConnection(options.Connection ?? meta.Connection ?? route?.Connection);
        var queueName = options.Queue ?? meta.Queue ?? route?.Queue ?? connection.Queue;
        return ApplyForwards(connection, queueName, resolveConnection);
    }

    public string ResolveQueue(
        Job job, QueueConnection connection, string? explicitQueue, Func<string?, QueueConnection> resolveConnection)
    {
        ArgumentNullException.ThrowIfNull(job);
        var meta = JobMetadata.For(job.GetType());
        routes.TryGetValue(job.GetType(), out var route);
        var queueName = explicitQueue ?? meta.Queue ?? route?.Queue ?? connection.Queue;
        return ApplyForwards(connection, queueName, resolveConnection).Queue;
    }

    private (QueueConnection Connection, string Queue) ApplyForwards(
        QueueConnection connection, string queueName, Func<string?, QueueConnection> resolveConnection)
    {
        if (forwards.IsEmpty || !forwards.ContainsKey(queueName))
            return (connection, queueName);
        var visited = new HashSet<string>(StringComparer.Ordinal) { queueName };
        var currentConnection = connection;
        var currentQueue = queueName;
        while (forwards.TryGetValue(currentQueue, out var forward))
        {
            if (forward.Connection is not null)
                currentConnection = resolveConnection(forward.Connection);
            if (string.Equals(currentQueue, forward.Queue, StringComparison.Ordinal))
                break;
            if (!visited.Add(forward.Queue))
                throw new InvalidOperationException($"Queue forwarding cycle detected at '{forward.Queue}'.");
            currentQueue = forward.Queue;
        }
        return (currentConnection, currentQueue);
    }

    private sealed record QueueRoute(string? Connection, string? Queue);

    private sealed record QueueForward(string Queue, string? Connection);
}
