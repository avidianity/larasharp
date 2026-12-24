using Larasharp.Framework.Authorization.Contracts;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Decides which primitives a caller may see and use.</summary>
internal static class McpAccess
{
    public static async Task<bool> AllowsAsync(
        McpPrimitive primitive,
        McpPrimitiveAttribute declared,
        McpInvocation call,
        McpRequest request,
        CancellationToken cancellationToken)
    {
        if (call.Scopes is { } granted && !declared.Scopes.All(granted.Contains))
            return false;
        if (declared.Ability is { } ability
            && !await call.Services.GetRequiredService<IGate>().AllowsAsync(ability, cancellationToken).ConfigureAwait(false))
            return false;
        try
        {
            return await primitive.AuthorizeAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && McpFailure.IsRefusal(error, call))
        {
            // A check that throws "forbidden" hides the primitive like one that returns false.
            return false;
        }
    }
}
