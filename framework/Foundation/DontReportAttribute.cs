namespace Larasharp.Framework.Foundation;

/// <summary>Marks an exception type as excluded from default exception reporting.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class DontReportAttribute : Attribute;
