namespace Larasharp.Framework.Mcp.Server;

/// <summary>A registered primitive: its class and what its attribute declares.</summary>
internal sealed record McpEntry<TAttribute>(string Key, Type Type, TAttribute Attribute)
    where TAttribute : McpPrimitiveAttribute
{
    public McpPrimitive Resolve(IServiceProvider services) => (McpPrimitive)services.GetRequiredService(Type);
}
