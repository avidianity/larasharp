namespace Larasharp.Framework.Authorization;

/// <summary>Declares the <see cref="Contracts.IResourcePolicy{T}"/> implementation for a resource type (Laravel 13 <c>#[UsePolicy]</c>).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = true)]
public sealed class UsePolicyAttribute : Attribute
{
    public UsePolicyAttribute(Type policyType)
    {
        ArgumentNullException.ThrowIfNull(policyType);
        PolicyType = policyType;
    }

    /// <summary>The policy implementation type associated with the attributed resource.</summary>
    public Type PolicyType { get; }
}
