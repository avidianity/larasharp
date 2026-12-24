using Larasharp.Framework.Authorization.Contracts;
using ModelContextProtocol.Protocol;
using System.Collections.Frozen;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>The protocol descriptions of a server's primitives. Building it checks the whole server definition.</summary>
internal sealed class McpCatalog
{
    private McpCatalog(
        FrozenDictionary<string, Tool> tools,
        FrozenDictionary<string, Prompt> prompts,
        IReadOnlyList<McpUriTemplate> templates)
    {
        Tools = tools;
        Prompts = prompts;
        Templates = templates;
    }

    public FrozenDictionary<string, Tool> Tools { get; }

    public FrozenDictionary<string, Prompt> Prompts { get; }

    /// <summary>Gets resource addresses from the most to the least specific: exact URIs, then templates with more literal characters.</summary>
    public IReadOnlyList<McpUriTemplate> Templates { get; }

    public static McpCatalog Create(McpServerDefinition server, IServiceProvider services)
    {
        CheckAbilities(server, services);
        foreach (var resource in server.Resources.All)
            resource.Resolve(services);
        return new McpCatalog(
            server.Tools.All.ToFrozenDictionary(entry => entry.Key, entry => Describe(entry, server, services), StringComparer.Ordinal),
            server.Prompts.All.ToFrozenDictionary(entry => entry.Key, entry => Describe(entry, server, services), StringComparer.Ordinal),
            [.. server.Resources.All.Select(entry => new McpUriTemplate(entry))
                .OrderBy(template => template.IsTemplate)
                .ThenByDescending(template => template.LiteralLength)]);
    }

    private static Tool Describe(McpEntry<McpToolAttribute> entry, McpServerDefinition server, IServiceProvider services)
    {
        var tool = (McpToolBase)entry.Resolve(services);
        var declared = entry.Attribute;
        return new Tool
        {
            Name = declared.Name,
            Title = declared.Title,
            Description = declared.Description,
            InputSchema = tool.InputSchema(server.Types, services),
            OutputSchema = tool.OutputSchema(server.Types),
            Annotations = new ToolAnnotations
            {
                Title = declared.Title,
                ReadOnlyHint = declared.ReadOnly,
                DestructiveHint = !declared.ReadOnly && declared.Destructive,
                IdempotentHint = declared.ReadOnly || declared.Idempotent,
                OpenWorldHint = declared.OpenWorld,
            },
        };
    }

    private static Prompt Describe(McpEntry<McpPromptAttribute> entry, McpServerDefinition server, IServiceProvider services) => new()
    {
        Name = entry.Attribute.Name,
        Title = entry.Attribute.Title,
        Description = entry.Attribute.Description,
        Arguments = ((McpPromptBase)entry.Resolve(services)).Arguments(server.Types, services),
    };

    private static void CheckAbilities(McpServerDefinition server, IServiceProvider services)
    {
        var abilities = server.Tools.All.Select(entry => entry.Attribute.Ability)
            .Concat(server.Resources.All.Select(entry => entry.Attribute.Ability))
            .Concat(server.Prompts.All.Select(entry => entry.Attribute.Ability))
            .OfType<string>()
            .ToArray();
        if (abilities.Length == 0)
            return;
        var gate = services.GetRequiredService<IGate>();
        var unknown = Array.Find(abilities, ability => !gate.HasAbility(ability));
        if (unknown is not null)
            throw new InvalidOperationException($"The MCP server '{server.Name}' uses the ability '{unknown}', which is not registered.");
    }
}
