using Larasharp.Framework.Http.Contracts;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Routing;

/// <summary>Validates that an incoming request carries a valid signed URL before executing the action.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class SignedAttribute : Attribute, IAsyncActionFilter
{
    /// <summary>When true, validates a relative signature excluding scheme, host, and port.</summary>
    public bool Relative { get; set; }

    /// <summary>Query parameter names to ignore when computing the expected signature.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "C# attribute named properties require array types for collection arguments.")]
    public string[] IgnoreQuery { get; set; } = [];

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var generator = context.HttpContext.RequestServices.GetRequiredService<ISignedUrlGenerator>();
        if (!generator.HasValidSignature(context.HttpContext.Request, absolute: !Relative, IgnoreQuery))
            throw new InvalidSignatureException();

        await next().ConfigureAwait(false);
    }
}
