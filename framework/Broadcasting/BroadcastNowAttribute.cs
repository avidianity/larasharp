namespace Larasharp.Framework.Broadcasting;

/// <summary>Marks a broadcastable event to bypass the queue and broadcast immediately.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class BroadcastNowAttribute : Attribute;
