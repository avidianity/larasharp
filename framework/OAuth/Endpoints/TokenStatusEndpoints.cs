using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Exceptions;
using Larasharp.Framework.OAuth.Tokens;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Larasharp.Framework.OAuth.Endpoints;

/// <summary>Revokes tokens and tells trusted clients whether a token is active.</summary>
internal static class TokenStatusEndpoints
{
    internal static async Task RevokeAsync(HttpContext context)
    {
        var (client, token) = await ReadAsync(context).ConfigureAwait(false);
        await context.RequestServices.GetRequiredService<TokenInspector>()
            .RevokeAsync(token, client.Id, context.RequestAborted).ConfigureAwait(false);
    }

    internal static async Task IntrospectAsync(HttpContext context)
    {
        var (client, token) = await ReadAsync(context).ConfigureAwait(false);
        if (!client.IsConfidential || client.IsSelfRegistered)
            throw OAuthException.InvalidClient("Only confidential clients that the application created can introspect tokens.");
        var options = context.RequestServices.GetRequiredService<OAuthOptions>();
        await LimitClientAsync(context, client, options.IntrospectionsPerMinute).ConfigureAwait(false);
        var inspector = context.RequestServices.GetRequiredService<TokenInspector>();
        var access = await inspector.InspectAsync(token, context.RequestAborted).ConfigureAwait(false);
        var refresh = access is null
            ? await inspector.InspectRefreshTokenAsync(token, client.Id, context.RequestAborted).ConfigureAwait(false)
            : null;
        var issuer = context.RequestServices.GetRequiredService<OAuthAddresses>().Issuer;
        await OAuthResponse.WriteAsync(context, StatusCodes.Status200OK, json =>
        {
            json.WriteBoolean("active", access is not null || refresh is not null);
            if (access is not null)
            {
                WriteClaims(json, issuer, access.ClientId, access.Subject, access.Audiences[0], access.Scopes, access.ExpiresAt);
                json.WriteString("token_type", "Bearer");
                json.WriteNumber("iat", access.IssuedAt.ToUnixTimeSeconds());
                json.WriteString("jti", access.Id);
            }
            else if (refresh is var (grant, expiresAt))
            {
                WriteClaims(json, issuer, grant.ClientId, grant.UserId ?? grant.ClientId, grant.Resource, grant.Scopes, expiresAt);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Counts the request for its client. A refused request no longer counts for its address, which other clients share.</summary>
    private static async Task LimitClientAsync(HttpContext context, OAuthClient client, int maximum)
    {
        var limiter = context.RequestServices.GetRequiredService<RequestLimiter>();
        try
        {
            await limiter.HitAsync(OAuthLimiters.IntrospectionClient, client.Id, maximum, context.RequestAborted).ConfigureAwait(false);
        }
        catch (HttpException)
        {
            var address = context.RequestServices.GetRequiredService<IOptions<HttpOptions>>().Value.Caller(context);
            await limiter.ReleaseAsync(OAuthLimiters.Introspection, address, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static void WriteClaims(
        Utf8JsonWriter json, string issuer, string clientId, string subject, string audience, IEnumerable<string> scopes, DateTimeOffset expiresAt)
    {
        json.WriteString("iss", issuer);
        json.WriteString("client_id", clientId);
        json.WriteString("sub", subject);
        json.WriteString("aud", audience);
        json.WriteString("scope", ScopeList.Format(scopes));
        json.WriteNumber("exp", expiresAt.ToUnixTimeSeconds());
    }

    private static async Task<(OAuthClient Client, string Token)> ReadAsync(HttpContext context)
    {
        var form = await OAuthParameters.ReadFormAsync(context).ConfigureAwait(false);
        var client = await context.RequestServices.GetRequiredService<ClientAuthenticator>()
            .AuthenticateAsync(context, form, context.RequestAborted).ConfigureAwait(false);
        return (client, form.Required("token"));
    }
}
