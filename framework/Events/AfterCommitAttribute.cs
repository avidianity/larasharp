namespace Larasharp.Framework.Events;

/// <summary>Defers an event or inline listener until the ambient database transaction commits.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class AfterCommitAttribute : Attribute;
