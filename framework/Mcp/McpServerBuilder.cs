using Larasharp.Framework.Mcp.Server;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Mcp;

/// <summary>Declares one MCP server: its primitives, JSON metadata, callers, and limits.</summary>
public sealed class McpServerBuilder
{
    private readonly IServiceCollection services;
    private readonly McpServerDefinition definition;

    internal McpServerBuilder(IServiceCollection services, McpServerDefinition definition)
    {
        this.services = services;
        this.definition = definition;
    }

    /// <summary>Sets the version that clients see.</summary>
    public McpServerBuilder Version(string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        definition.Version = version;
        return this;
    }

    /// <summary>Sets the title shown to people.</summary>
    public McpServerBuilder Title(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        definition.Title = title;
        return this;
    }

    /// <summary>Tells the model how to use the server as a whole.</summary>
    public McpServerBuilder Instructions(string instructions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        definition.Instructions = instructions;
        return this;
    }

    /// <summary>Adds source-generated JSON metadata for input and output records.</summary>
    public McpServerBuilder Json(IJsonTypeInfoResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        definition.Resolvers.Add(resolver);
        return this;
    }

    /// <summary>Adds a tool.</summary>
    public McpServerBuilder Tool<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TTool>()
        where TTool : McpToolBase
    {
        definition.Tools.Add(typeof(TTool), Attribute<TTool, McpToolAttribute>());
        services.TryAddScoped<TTool>();
        return this;
    }

    /// <summary>Adds a resource or resource template.</summary>
    public McpServerBuilder Resource<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TResource>()
        where TResource : McpResource
    {
        definition.Resources.Add(typeof(TResource), Attribute<TResource, McpResourceAttribute>());
        services.TryAddScoped<TResource>();
        return this;
    }

    /// <summary>Adds a prompt.</summary>
    public McpServerBuilder Prompt<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TPrompt>()
        where TPrompt : McpPromptBase
    {
        definition.Prompts.Add(typeof(TPrompt), Attribute<TPrompt, McpPromptAttribute>());
        services.TryAddScoped<TPrompt>();
        return this;
    }

    /// <summary>Requires callers over HTTP to authenticate with one of the named guards, tried in order.</summary>
    public McpServerBuilder Guard(params string[] guards)
    {
        ArgumentNullException.ThrowIfNull(guards);
        if (guards.Length == 0)
            throw new ArgumentException("Name at least one guard.", nameof(guards));
        foreach (var guard in guards)
            ArgumentException.ThrowIfNullOrWhiteSpace(guard);
        definition.Guards = [.. guards];
        return this;
    }

    /// <summary>Makes the server an OAuth protected resource. Requires <see cref="Guard"/>.</summary>
    public McpServerBuilder OAuth(Action<McpOAuthOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(definition.OAuth ??= new McpOAuthOptions());
        return this;
    }

    /// <summary>States that callers without authentication may use this server over HTTP, which silences the startup warning.</summary>
    public McpServerBuilder AllowAnonymous()
    {
        definition.AllowsAnonymous = true;
        return this;
    }

    /// <summary>
    /// States that the server runs only through <c>mcp:serve</c>, so it cannot be mapped to a route.
    /// Its primitives may declare scopes, but stdio never checks them.
    /// </summary>
    public McpServerBuilder StdioOnly()
    {
        definition.IsStdioOnly = true;
        return this;
    }

    /// <summary>Accepts browser requests from these origins as well as from <c>APP_URL</c>.</summary>
    public McpServerBuilder AllowedOrigins(params string[] origins)
    {
        ArgumentNullException.ThrowIfNull(origins);
        foreach (var origin in origins)
            definition.AllowedOrigins.Add(McpOrigin.Parse(origin));
        return this;
    }

    /// <summary>Sets how many entries one list page holds. The default is 50.</summary>
    public McpServerBuilder PageSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        definition.PageSize = size;
        return this;
    }

    /// <summary>Resolves the user that stdio calls act as. Without it, stdio calls act as a guest.</summary>
    public McpServerBuilder LocalUser(Func<IServiceProvider, CancellationToken, Task<ClaimsPrincipal?>> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        definition.LocalUser = resolve;
        return this;
    }

    private static TAttribute Attribute<TPrimitive, TAttribute>()
        where TAttribute : McpPrimitiveAttribute =>
        typeof(TPrimitive).GetCustomAttribute<TAttribute>(inherit: false)
        ?? throw new InvalidOperationException($"{typeof(TPrimitive).Name} needs [{typeof(TAttribute).Name[..^nameof(System.Attribute).Length]}].");
}
