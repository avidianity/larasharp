using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Larasharp.Framework.Http.Authorization;

/// <summary>Authorizes a controller or action through <see cref="IGate"/> before execution (Laravel <c>can</c> middleware).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class CanAttribute : Attribute, IAsyncActionFilter
{
    /// <summary>Requires the resource-less <paramref name="ability"/> to be allowed.</summary>
    public CanAttribute(string ability)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ability);
        Ability = ability;
    }

    /// <summary>Requires the class-level <paramref name="ability"/> on <paramref name="resourceType"/>'s policy to be allowed.</summary>
    public CanAttribute(string ability, Type resourceType)
        : this(ability)
    {
        ArgumentNullException.ThrowIfNull(resourceType);
        ResourceType = resourceType;
    }

    /// <summary>The required ability name.</summary>
    public string Ability { get; }

    /// <summary>Optional resource type for class-level policy checks (such as <c>create</c> or <c>viewAny</c>).</summary>
    public Type? ResourceType { get; }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var gate = context.HttpContext.RequestServices.GetRequiredService<IGate>();
        var cancellationToken = context.HttpContext.RequestAborted;
        if (ResourceType is null)
            await gate.AuthorizeAsync(Ability, cancellationToken).ConfigureAwait(false);
        else
            await PolicyResolver.AuthorizeResourceTypeAsync(gate, ResourceType, Ability, cancellationToken).ConfigureAwait(false);

        await next().ConfigureAwait(false);
    }
}
