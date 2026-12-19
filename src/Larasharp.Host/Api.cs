using Larasharp.Platform;

namespace Larasharp.Host;

internal static class Api
{
    public static WebApplication Create(string[] args)
    {
        var app = WebApplication.CreateBuilder(args).Build();
        var version = typeof(Api).Assembly.GetName().Version!.ToString(3);
        app.MapGet("/health", () => new Health("ok", version));
        return app;
    }
}
