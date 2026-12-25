using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Mcp.Server;
using System.Security.Claims;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>Checks the origin, the caller, and the token before a request reaches the protocol library.</summary>
internal sealed class McpHttpGate
{
    private readonly McpServerDefinition server;
    private readonly HashSet<string> origins;
    private readonly Uri? address;
    private readonly IScopedApplication? application;

    public McpHttpGate(McpServerDefinition server, McpProtectedResource? resource, IServiceProvider services)
    {
        this.server = server;
        Resource = resource;
        origins = new HashSet<string>(server.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
        address = services.GetService<ApplicationOptions>()?.App.Url;
        application = services.GetService<IScopedApplication>();
    }

    public McpProtectedResource? Resource { get; }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        CheckOrigin(context.Request);
        if (server.Guards.Count > 0)
        {
            var user = await AuthenticateAsync(context).ConfigureAwait(false);
            if (Resource is not null)
                await CheckTokenAsync(context, user, Resource).ConfigureAwait(false);
        }

        await next(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses unknown origins, which stops web pages from reaching the server through DNS rebinding.
    /// The Host header is under the attacker's control in that attack, so it is never compared.
    /// </summary>
    private void CheckOrigin(HttpRequest request)
    {
        if (request.Headers.Origin is { Count: > 0 } origin
            && (McpOrigin.TryParse(origin.ToString()) is not { } value || !IsAllowed(value)))
            throw HttpException.Forbidden("This origin may not use the MCP server.");
    }

    /// <summary>Accepts the listed origins and the origin of the application, which has the host of the scope inside one.</summary>
    private bool IsAllowed(string origin) =>
        origins.Contains(origin)
        || (address is not null
            && application is null or { HasHost: true }
            && string.Equals(origin, McpOrigin.Of(application?.Apply(address, isOwn: true) ?? address), StringComparison.OrdinalIgnoreCase));

    private async Task<ClaimsPrincipal> AuthenticateAsync(HttpContext context)
    {
        var auth = context.RequestServices.GetRequiredService<IAuthManager>();
        if (context.User.Identity is { IsAuthenticated: true } identity
            && server.Guards.Contains(identity.AuthenticationType, StringComparer.OrdinalIgnoreCase))
        {
            auth.SetUser(context.User);
            return context.User;
        }

        var request = AuthRequest.FromHttpContext(context);
        foreach (var guard in server.Guards)
        {
            var result = await auth.AuthenticateAsync(request, guard, context.RequestAborted).ConfigureAwait(false);
            if (result is { IsAuthenticated: true, Principal: { } user })
            {
                context.User = user;
                return user;
            }
        }

        throw Resource is null
            ? new AuthenticationException("Unauthenticated.", AuthenticationException.DefaultScheme, server.Guards[^1])
            : Resource.Unauthenticated(context.Request.Headers.Authorization.Count > 0);
    }

    private async Task CheckTokenAsync(HttpContext context, ClaimsPrincipal user, McpProtectedResource resource)
    {
        if (!resource.IsAudience(user))
            throw resource.Unauthenticated(tokenSent: true);
        var granted = resource.GrantedScopes(user);
        McpHttpScope.SetGrantedScopes(context, granted);
        var needed = server.HasPrimitiveScopes
            ? resource.RequiredScopes.Concat(await McpScopeReader.ReadAsync(context, server, granted).ConfigureAwait(false))
            : resource.RequiredScopes;
        var scopes = needed.Distinct(StringComparer.Ordinal).ToArray();
        if (!scopes.All(granted.Contains))
            throw resource.InsufficientScope(scopes);
    }
}
