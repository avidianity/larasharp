using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Http.Features;

namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>Finds the tenant of a request and runs the rest of the pipeline inside it, with services of a new scope.</summary>
internal sealed class TenancyMiddleware(RequestDelegate next, TenancyManager tenancy, TenancyOptions options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<HealthRouteAttribute>() is not null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (IsCentralHost(context.Request.Host))
        {
            if (endpoint is not null && !IsCentralRoute(endpoint))
                throw HttpException.NotFound();
            await next(context).ConfigureAwait(false);
            return;
        }

        if (endpoint is not null && IsCentralRoute(endpoint))
            throw HttpException.NotFound();
        var found = await ResolveAsync(context).ConfigureAwait(false);
        if (await TryRefuseAsync(context, endpoint, found).ConfigureAwait(false))
            return;
        var tenant = Available(found);
        tenancy.AddToLogs(tenant);
        await RunInTenantAsync(context, tenant).ConfigureAwait(false);
    }

    private static bool IsCentralRoute(Endpoint endpoint) => endpoint.Metadata.GetMetadata<CentralRouteAttribute>() is not null;

    private static async Task<bool> TryRefuseAsync(HttpContext context, Endpoint? endpoint, Tenant? tenant) =>
        TenantStates.StateOf(tenant?.Status) is var state and not ScopeState.Open
        && endpoint?.Metadata.GetMetadata<IScopeRefusal>() is { } refusal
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

    private bool IsCentralHost(HostString host) =>
        TenantHostname.TryNormalize(host.Value) is { } hostname && options.NormalizedCentralHosts.Contains(hostname);

    private Tenant Available(Tenant? tenant) => tenant?.Status switch
    {
        TenantStatus.Active => tenant,
        TenantStatus.Paused => throw HttpException.ServiceUnavailable(options.PauseRetryAfter),
        TenantStatus.Provisioning => throw HttpException.ServiceUnavailable(),
        _ => throw HttpException.NotFound(),
    };

    private Task RunInTenantAsync(HttpContext context, Tenant tenant) => tenancy.RunAsync(tenant, async services =>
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
    });
}
