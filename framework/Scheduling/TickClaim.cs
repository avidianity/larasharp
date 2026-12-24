using Larasharp.Framework.Queue.Locks;

namespace Larasharp.Framework.Scheduling;

/// <summary>Whether a scheduler may run one tick of a task, and the lock to release when the task does not start.</summary>
internal readonly record struct TickClaim(bool Granted, JobLock? Lock);
