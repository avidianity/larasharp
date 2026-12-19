namespace Larasharp.Framework.Queue.Locks;

/// <summary>A lock held on behalf of a job until it finishes.</summary>
/// <param name="Key">The lock key.</param>
/// <param name="Owner">The owner token.</param>
/// <param name="Ttl">How long the lock lasts if the job never finishes.</param>
public sealed record JobLock(string Key, string Owner, TimeSpan Ttl);
