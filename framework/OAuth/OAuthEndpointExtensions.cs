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
        var group = endpoints.MapGroup(string.Empty)
            .WithMetadata(new OAuthEndpointMetadata(), new ThrottleAttribute(OAuthOptions.Limiter));
        var issuerPath = new Uri(options.Issuer).AbsolutePath.TrimEnd('/');
        group.MapGet($"/.well-known/oauth-authorization-server{issuerPath}", (RequestDelegate)DiscoveryEndpoints.MetadataAsync);

        var routes = group.MapGroup(options.Path);
        routes.MapGet("/jwks", (RequestDelegate)DiscoveryEndpoints.KeysAsync);
        routes.MapGet("/authorize", OAuthResponse.Private(AuthorizeEndpoint.HandleAsync));
        routes.MapGet("/requests/{id}", OAuthResponse.Private(ConsentEndpoints.ShowAsync));
        routes.MapPost("/requests/{id}/approve", OAuthResponse.Private(ConsentEndpoints.ApproveAsync));
        routes.MapPost("/requests/{id}/deny", OAuthResponse.Private(ConsentEndpoints.DenyAsync));
        routes.MapPost("/token", OAuthResponse.Private(TokenEndpoint.HandleAsync));
        routes.MapPost("/revoke", OAuthResponse.Private(TokenStatusEndpoints.RevokeAsync));
        routes.MapPost("/introspect", OAuthResponse.Private(TokenStatusEndpoints.IntrospectAsync));
        if (options.DynamicClientRegistration)
            routes.MapPost("/register", OAuthResponse.Private(RegistrationEndpoint.HandleAsync));
        return group;
    }
}
