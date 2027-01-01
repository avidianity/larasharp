namespace Larasharp.Framework.Testing.Runner;

/// <summary>Marks a test class or method so Test Impact Analysis always executes it live instead of replaying a cached result.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
public sealed class TiaAlwaysRunAttribute : Attribute;
