using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;

namespace Larasharp.App.Routes;

internal static class ApiRoutes
{
    internal static void Map(RouteGroupBuilder routes, IEnumerable<IModule> modules, IEnumerable<IEndpoint> endpoints)
    {
        foreach (var module in modules)
            module.MapEndpoints(routes);
        foreach (var endpoint in endpoints)
            endpoint.Map(routes);
    }
}
