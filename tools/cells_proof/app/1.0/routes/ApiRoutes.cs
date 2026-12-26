using Larasharp.Framework.Broadcasting.Server;

namespace Shop.App.Routes;

internal static class ApiRoutes
{
    internal static void Map(WebApplication app)
    {
        app.MapControllers();
        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
    }
}
