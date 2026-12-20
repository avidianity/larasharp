using Microsoft.AspNetCore.OpenApi;

namespace Larasharp.Framework.OpenApi;

/// <summary>Document identity is independent of controller routes and the application build.</summary>
public sealed record OpenApiSettings(string Name, string Version)
{
    public string? Title { get; init; }
    public bool RegisterInHttpHost { get; init; }
    public Action<OpenApiOptions>? Configure { get; init; }
}
