using Larasharp.Framework.Foundation.Contracts;
using Microsoft.AspNetCore.OutputCaching;

namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>Adds the tenant to the key of every answer that the output cache of ASP.NET Core stores for a shared host.</summary>
internal sealed class TenantOutputCachePolicy(TenancyOptions options, IIsolationScope isolation) : IOutputCachePolicy
{
    public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (isolation.Current is { } scope)
            context.CacheVaryByRules.VaryByValues["larasharp:scope"] = scope;
        return ValueTask.CompletedTask;
    }

    public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellation) => ValueTask.CompletedTask;

    /// <summary>Stores nothing when <c>UseOutputCache</c> comes before <c>UseTenancy</c>, because the key then has no tenant.</summary>
    public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellation)
    {
        if (isolation.Current is null && options.IsSharedHost(context.HttpContext.Request.Host.Value))
            context.AllowCacheStorage = false;
        return ValueTask.CompletedTask;
    }
}
