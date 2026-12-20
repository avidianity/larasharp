namespace Larasharp.Framework.Events;

/// <summary>Marks an event that must never be serialized onto a queue.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class InlineEventAttribute : Attribute;
