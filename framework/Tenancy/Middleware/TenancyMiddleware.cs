using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Http.Features;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>Finds the tenant of a request and runs the rest of the pipeline inside it, with services of a new scope.</summary>
internal sealed class TenancyMiddleware(RequestDelegate next, TenancyManager tenancy, TenantVisits visits, TenancyOptions options)
{
    private readonly SharedHost shared = new(options);

    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<HealthRouteAttribute>() is not null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var isCentral = options.IsCentralHost(context.Request.Host.Value);
        var isShared = options.IsSharedHost(context.Request.Host.Value);
        if (isShared)
            shared.KeepOutOfCaches(context);
        if (endpoint is not null && IsCentralRoute(endpoint) != isCentral)
            throw HttpException.NotFound();
        if (isCentral)
            await next(context).ConfigureAwait(false);
        else
            await ServeTenantAsync(context, endpoint, isShared).ConfigureAwait(false);
    }

    private async Task ServeTenantAsync(HttpContext context, Endpoint? endpoint, bool isShared)
    {
        if (isShared && endpoint?.Metadata.GetMetadata<ScopeHostMetadata>() is { } own)
            throw HttpException.NotFound(own.Explanation);
        var (found, refusal) = await FindAsync(context).ConfigureAwait(false);
        if (found is { Status: TenantStatus.Active })
        {
            if (isShared)
                TenantCookies.Separate(context, found);
            if (await visits.TryRunAsync(found, () => RunInTenantAsync(context, found)).ConfigureAwait(false))
                return;
            found = found with { Status = TenantStatus.Paused };
        }

        if (found is null && isShared)
            refusal ??= shared.MissingTenant(context.Request);
        await RefuseAsync(context, endpoint, found?.Status, refusal).ConfigureAwait(false);
    }

    private async Task RefuseAsync(HttpContext context, Endpoint? endpoint, TenantStatus? status, HttpException? refusal)
    {
        var state = refusal is null ? TenantStates.StateOf(status) : ScopeState.Unknown;
        if (!await TryRefuseAsync(context, endpoint, state).ConfigureAwait(false))
            throw refusal ?? Unavailable(status);
    }

    /// <summary>Returns the tenant, or the final refusal of a request that names none or several. Any other failure passes, so clients try again.</summary>
    private static async Task<(Tenant? Found, HttpException? Refusal)> FindAsync(HttpContext context)
    {
        try
        {
            return (await ResolveAsync(context).ConfigureAwait(false), null);
        }
        catch (HttpException error) when (error.Status is StatusCodes.Status400BadRequest or StatusCodes.Status404NotFound)
        {
            return (null, error);
        }
    }

    private static bool IsCentralRoute(Endpoint endpoint) => endpoint.Metadata.GetMetadata<CentralRouteAttribute>() is not null;

    private static async Task<bool> TryRefuseAsync(HttpContext context, Endpoint? endpoint, ScopeState state) =>
        endpoint?.Metadata.GetMetadata<IScopeRefusal>() is { } refusal
        && await refusal.TryRefuseAsync(context, state).ConfigureAwait(false);

    private static async Task<Tenant?> ResolveAsync(HttpContext context)
    {
        Tenant? found = null;
        foreach (var resolver in context.RequestServices.GetServices<ITenantResolver>())
        {
            var tenant = await resolver.ResolveAsync(context, context.RequestAborted).ConfigureAwait(false);
            if (found is not null && tenant is not null && tenant.Id != found.Id)
                throw HttpException.FromStatus(StatusCodes.Status400BadRequest);
            found ??= tenant;
        }

        return found;
    }

    private HttpException Unavailable(TenantStatus? status) => status switch
    {
        TenantStatus.Paused => HttpException.ServiceUnavailable(options.PauseRetryAfter),
        TenantStatus.Provisioning => HttpException.ServiceUnavailable(),
        _ => HttpException.NotFound(),
    };

    private Task RunInTenantAsync(HttpContext context, Tenant tenant)
    {
        tenancy.AddToLogs(tenant);
        KeepVisitUntilCompleted(context.Response);
        return tenancy.RunAsync(tenant, services => RunAsync(context, services));
    }

    /// <summary>The server calls the response callbacks after the pipeline, and disposes what was registered first last.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The response disposes it.")]
    private static void KeepVisitUntilCompleted(HttpResponse response)
    {
        if (TenantVisits.Current?.Hold() is { } visit)
            response.RegisterForDispose(visit);
    }

    private async Task RunAsync(HttpContext context, IServiceProvider services)
    {
        var outer = context.RequestServices;
        var response = context.Features.GetRequiredFeature<IHttpResponseFeature>();
        context.RequestServices = services;
        context.Features.Set<IHttpResponseFeature>(new TenantResponse(response, tenancy));
        // The item stays after the pipeline ends, so central work and late callbacks do not take the user of the tenant for their own.
        context.Items[IsolationFlow.RequestItem] = IsolationFlow.Current;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            context.Features.Set(response);
            context.RequestServices = outer;
        }
    }
}
