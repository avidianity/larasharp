namespace Larasharp.Framework.Queue.Events;

/// <summary>Raised when a worker loop stops.</summary>
/// <param name="Connection">The connection name.</param>
/// <param name="Reason">Why the worker stopped.</param>
public sealed record WorkerStoppingEvent(string Connection, Workers.WorkerStop Reason);
