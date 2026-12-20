using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http;

namespace Larasharp.App.Config;

internal static class AppConfig
{
    internal static ApplicationOptions Load(string root) => ApplicationOptions.Load(Path.Combine(root, ".env"));

    internal static void ConfigureHttp(HttpOptions http, ApplicationOptions settings) =>
        http.RateLimits[HttpOptions.DefaultLimiter] = settings.RateLimits.PerMinute;
}
