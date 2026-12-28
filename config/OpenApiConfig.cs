using Larasharp.Framework.OpenApi;

namespace Larasharp.App.Config;

internal static class OpenApiConfig
{
    internal static OpenApiSettings Document { get; } = new("api", "current") { Title = "Larasharp.App" };
}
