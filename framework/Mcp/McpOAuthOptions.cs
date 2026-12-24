using System.Security.Claims;

namespace Larasharp.Framework.Mcp;

/// <summary>Describes a server as an OAuth protected resource. It works with any authorization server.</summary>
public sealed class McpOAuthOptions
{
    private static readonly string[] ScopeClaims = ["scope", "scp"];

    internal List<Uri> Servers { get; } = [];
    internal List<string> RequiredScopes { get; } = [];
    internal Uri? ResourceUri { get; private set; }
    internal Func<ClaimsPrincipal, string, bool> Audience { get; private set; } = HasAudience;
    internal Func<ClaimsPrincipal, IEnumerable<string>> GrantedScopes { get; private set; } = ReadScopes;

    /// <summary>Adds the issuer URL of an authorization server that issues tokens for this server.</summary>
    public McpOAuthOptions AuthorizationServer(string issuer)
    {
        Servers.Add(AbsoluteUri(issuer, nameof(issuer)));
        return this;
    }

    /// <summary>Requires these scopes for every request.</summary>
    public McpOAuthOptions Scopes(params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        RequiredScopes.AddRange(scopes);
        return this;
    }

    /// <summary>Overrides the resource identifier. The default is <c>APP_URL</c> plus the route.</summary>
    public McpOAuthOptions Resource(string resource)
    {
        ResourceUri = AbsoluteUri(resource, nameof(resource));
        return this;
    }

    /// <summary>
    /// Replaces the audience check, which by default requires an <c>aud</c> claim equal to the resource identifier.
    /// Return true only when the token was issued for the given resource.
    /// </summary>
    public McpOAuthOptions ValidateAudience(Func<ClaimsPrincipal, string, bool> validate)
    {
        ArgumentNullException.ThrowIfNull(validate);
        Audience = validate;
        return this;
    }

    /// <summary>
    /// Replaces how granted scopes are read, which by default uses the <c>scope</c> and <c>scp</c> claims.
    /// Return implied scopes too when some scopes include others.
    /// </summary>
    public McpOAuthOptions ReadScopesWith(Func<ClaimsPrincipal, IEnumerable<string>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        GrantedScopes = read;
        return this;
    }

    private static bool HasAudience(ClaimsPrincipal user, string resource) =>
        user.FindAll("aud").Any(claim => string.Equals(claim.Value.TrimEnd('/'), resource, StringComparison.Ordinal));

    private static IEnumerable<string> ReadScopes(ClaimsPrincipal user) =>
        ScopeClaims.SelectMany(user.FindAll)
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static Uri AbsoluteUri(string value, string parameter) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
            ? uri
            : throw new ArgumentException("Use an absolute http or https URL without a query or fragment.", parameter);
}
