namespace Larasharp.Framework.Events;

/// <summary>Marks a listener that runs on the queue after the commit. Queued listeners must tolerate running twice.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ShouldQueueAttribute : Attribute;
