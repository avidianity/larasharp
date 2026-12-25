using Larasharp.Framework.Tenancy.Router;

namespace Larasharp.Framework.Tenancy;

/// <summary>Adds the router for cells to a web application.</summary>
public static class CellRouterExtensions
{
    /// <summary>Sends every request that no other endpoint takes to the cell of its tenant.</summary>
    /// <param name="routes">The web application, whose services <see cref="CellsRouterTenancyServiceProvider"/> registered.</param>
    public static IEndpointConventionBuilder MapCellRouter(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var router = routes.ServiceProvider.GetService<RequestRouter>()
            ?? throw new InvalidOperationException($"Call 'new {nameof(CellsRouterTenancyServiceProvider)}().Register(builder.Services)' before the application is built.");
        return routes.MapFallback("/{**path}", router.RouteAsync);
    }
}
