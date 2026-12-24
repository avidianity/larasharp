using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Mcp.Server;
using System.Security.Claims;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>Uses the scope of the HTTP request, which the framework middleware already bound.</summary>
internal sealed class McpHttpScope(HttpContext context) : McpCallScope
{
    private static readonly object ScopesKey = new();

    public static void SetGrantedScopes(HttpContext context, IReadOnlySet<string> scopes) => context.Items[ScopesKey] = scopes;

    public override Task<T> RunAsync<T>(
        Func<IServiceProvider, ClaimsPrincipal?, IReadOnlySet<string>?, Task<T>> action, CancellationToken cancellationToken)
    {
        var services = context.RequestServices;
        var user = services.GetService<IAuthManager>()?.User ?? (context.User.Identity?.IsAuthenticated == true ? context.User : null);
        return action(services, user, context.Items[ScopesKey] as IReadOnlySet<string>);
    }
}
