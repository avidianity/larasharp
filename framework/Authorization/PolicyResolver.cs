using Larasharp.Framework.Authorization.Contracts;
using System.Collections.Concurrent;
using System.Reflection;

namespace Larasharp.Framework.Authorization;

/// <summary>Resolves registered or <see cref="UsePolicyAttribute"/>-declared resource policies and dispatches type-level checks.</summary>
public static class PolicyResolver
{
    private static readonly ConcurrentDictionary<Type, Func<IGate, string, CancellationToken, ValueTask<AuthorizationResponse>>> TypeAuthorizers = new();
    private static readonly MethodInfo GenericAuthorizeMethod = typeof(PolicyResolver)
        .GetMethod(nameof(AuthorizeGenericAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    internal static IResourcePolicy<T>? ResolveResourcePolicy<T>(IServiceProvider services, out bool owned)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        owned = false;
        var registered = services.GetService<IResourcePolicy<T>>();
        if (registered is not null)
            return registered;

        var policyType = ResolveAttributedPolicyType<T>();
        if (policyType is null)
            return null;

        if (services.GetService(policyType) is IResourcePolicy<T> resolved)
            return resolved;

        owned = true;
        return (IResourcePolicy<T>)ActivatorUtilities.CreateInstance(services, policyType);
    }

    internal static bool HasPolicy<T>(IServiceProvider services, string? ability)
        where T : notnull
    {
        if (!string.IsNullOrWhiteSpace(ability))
        {
            if (services.GetKeyedService<IAsyncPolicy<T>>(ability) is not null
                || services.GetKeyedService<IPolicy<T>>(ability) is not null)
            {
                return true;
            }
        }

        return services.GetService<IResourcePolicy<T>>() is not null
            || ResolveAttributedPolicyType<T>() is not null;
    }

    private static Type? ResolveAttributedPolicyType<T>()
        where T : notnull
    {
        var attribute = typeof(T).GetCustomAttribute<UsePolicyAttribute>(inherit: true);
        if (attribute is null)
            return null;

        if (!typeof(IResourcePolicy<T>).IsAssignableFrom(attribute.PolicyType))
        {
            throw new InvalidOperationException(
                $"Policy type '{attribute.PolicyType.FullName}' does not implement IResourcePolicy<{typeof(T).Name}>.");
        }

        return attribute.PolicyType;
    }

    /// <summary>Checks an ability against the resource type.</summary>
    public static ValueTask<AuthorizationResponse> AuthorizeResourceTypeAsync(
        IGate gate,
        Type resourceType,
        string ability,
        CancellationToken cancellationToken)
    {
        var invoker = TypeAuthorizers.GetOrAdd(resourceType, static type =>
            GenericAuthorizeMethod.MakeGenericMethod(type)
                .CreateDelegate<Func<IGate, string, CancellationToken, ValueTask<AuthorizationResponse>>>());
        return invoker(gate, ability, cancellationToken);
    }

    private static ValueTask<AuthorizationResponse> AuthorizeGenericAsync<T>(
        IGate gate,
        string ability,
        CancellationToken cancellationToken)
        where T : notnull =>
        gate.AuthorizeAsync<T>(ability, cancellationToken);
}
