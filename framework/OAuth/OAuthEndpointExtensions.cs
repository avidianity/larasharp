using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.OAuth.Endpoints;

namespace Larasharp.Framework.OAuth;

/// <summary>Maps the endpoints of the authorization server.</summary>
public static class OAuthEndpointExtensions
{
    /// <summary>Maps the metadata, authorize, consent, token, revoke, introspect, and key endpoints.</summary>
    /// <remarks>The registration endpoint exists only while dynamic client registration is on.</remarks>
    public static IEndpointConventionBuilder MapOAuth(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var options = endpoints.ServiceProvider.GetRequiredService<OAuthOptions>();
        var group = endpoints.MapGroup(string.Empty).WithMetadata(new OAuthEndpointMetadata());
        var issuerPath = OAuthResource.PathOf(options.Issuer)
            .Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
        group.MapGet($"/.well-known/oauth-authorization-server{issuerPath}", (RequestDelegate)DiscoveryEndpoints.MetadataAsync)
            .LimitTo(OAuthLimiters.Discovery);

        MapProtocol(group.MapGroup(options.Path), options);
        if (issuerPath.Length > 0)
            MapProtocol(group.MapGroup(issuerPath + options.Path), options);
        return group;
    }

    /// <summary>Maps the endpoints below one prefix.</summary>
    /// <remarks>
    /// A proxy or the host can remove the issuer path before routing, or leave it in the request path.
    /// An issuer with a path therefore gets the endpoints with and without it.
    /// </remarks>
    private static void MapProtocol(RouteGroupBuilder routes, OAuthOptions options)
    {
        routes.MapGet("/jwks", (RequestDelegate)DiscoveryEndpoints.KeysAsync).LimitTo(OAuthLimiters.Discovery);
        routes.MapGet("/authorize", OAuthResponse.Private(AuthorizeEndpoint.HandleAsync)).LimitTo(OAuthLimiters.Authorization);
        routes.MapGet("/requests/{id}", OAuthResponse.Private(ConsentEndpoints.ShowAsync)).LimitTo(OAuthLimiters.Authorization);
        routes.MapPost("/requests/{id}/approve", OAuthResponse.Private(ConsentEndpoints.ApproveAsync)).LimitTo(OAuthLimiters.Authorization);
        routes.MapPost("/requests/{id}/deny", OAuthResponse.Private(ConsentEndpoints.DenyAsync)).LimitTo(OAuthLimiters.Authorization);
        routes.MapPost("/token", OAuthResponse.Private(TokenEndpoint.HandleAsync)).LimitTo(OAuthLimiters.Token);
        routes.MapPost("/revoke", OAuthResponse.Private(TokenStatusEndpoints.RevokeAsync)).LimitTo(OAuthLimiters.Token);
        routes.MapPost("/introspect", OAuthResponse.Private(TokenStatusEndpoints.IntrospectAsync)).LimitTo(OAuthLimiters.Introspection);
        if (options.DynamicClientRegistration)
            routes.MapPost("/register", OAuthResponse.Private(RegistrationEndpoint.HandleAsync)).LimitTo(OAuthLimiters.Registration);
    }

    private static void LimitTo(this IEndpointConventionBuilder endpoint, string limiter) =>
        endpoint.WithMetadata(new ThrottleAttribute(limiter));
}
