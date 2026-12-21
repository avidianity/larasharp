namespace Larasharp.Framework.Queue.Attributes;

/// <summary>Marks a job class to fail immediately when an attempt times out.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class FailOnTimeoutAttribute : Attribute;
