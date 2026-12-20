namespace Larasharp.Framework.Http.RateLimiting;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ThrottleAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
