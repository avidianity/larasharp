using System.Security.Claims;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Gives each protocol request its services, caller, and granted scopes.</summary>
internal abstract class McpCallScope
{
    /// <summary>Runs an action with the services, caller, and OAuth scopes of one request.</summary>
    public abstract Task<T> RunAsync<T>(
        Func<IServiceProvider, ClaimsPrincipal?, IReadOnlySet<string>?, Task<T>> action, CancellationToken cancellationToken);
}
