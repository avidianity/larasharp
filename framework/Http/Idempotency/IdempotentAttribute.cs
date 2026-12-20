namespace Larasharp.Framework.Http.Idempotency;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IdempotentAttribute(bool required = false) : Attribute
{
    public bool Required { get; } = required;
}
