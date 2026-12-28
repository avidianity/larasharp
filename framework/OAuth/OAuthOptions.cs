using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Larasharp.Framework.OAuth;

/// <summary>Configures the authorization server: its scopes, resources, lifetimes, and client registration rules.</summary>
public sealed record OAuthOptions : ISettingsResolver<OAuthOptions>
{
    internal const string PrivateKeyName = "OAUTH_PRIVATE_KEY";
    internal const string NextKeyName = "OAUTH_NEXT_KEY";
    internal const string PreviousKeysName = "OAUTH_PREVIOUS_KEYS";

    public static string Section => "oauth";

    OAuthOptions ISettingsResolver<OAuthOptions>.Resolve(IServiceProvider services) =>
        ForApplication(services.GetService<AppOptions>());

    public static OAuthOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new OAuthOptions
        {
            Issuer = env.String("OAUTH_ISSUER", "").TrimEnd('/'),
            ConsentUrl = env.OptionalUri("OAUTH_CONSENT_URL"),
            PrivateKey = env.OptionalSecret(PrivateKeyName),
            NextKey = env.OptionalSecret(NextKeyName),
            PreviousKeys = [.. env.SecretList(PreviousKeysName).Select(static key => key.Reveal())],
        };
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        try
        {
            CheckFinal(services.GetService<OAuthOptions>() ?? this, services);
        }
        catch (InvalidOperationException error)
        {
            throw SettingsError.From(error);
        }
    }

    private static void CheckFinal(OAuthOptions options, IServiceProvider services)
    {
        options.RequirePositiveLimits();
        options.RequireAddresses(required: false);
        if (options.Issuer.Length > 0)
            options.RequireRoutes();
        // The key command validates the proposed set while it holds the file lock.
        if (services.GetService<RunningCommand>()?.Name == "oauth:keys")
            return;
        if (options.PrivateKey is not null || options.NextKey is not null || options.PreviousKeys.Count > 0)
            _ = SigningKeys.Load(options);
    }

    internal OAuthOptions ForApplication(AppOptions? app) => this with
    {
        Issuer = Issuer.Length > 0 ? Issuer : app?.Url?.AbsoluteUri.TrimEnd('/') ?? "",
        scopes = new(scopes, StringComparer.Ordinal),
        resources = [.. resources],
    };

    private Dictionary<string, OAuthScope> scopes = new(StringComparer.Ordinal);
    private List<OAuthResource> resources = [];

    /// <summary>Gets or sets the issuer URL. Defaults to <c>OAUTH_ISSUER</c>, then <c>APP_URL</c>.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Gets or sets the frontend page that signs the user in and asks for consent.</summary>
    public Uri? ConsentUrl { get; set; }

    /// <summary>Gets or sets the guard that identifies the user who approves a request. Defaults to the default guard.</summary>
    public string? UserGuard { get; set; }

    /// <summary>Gets or sets the path prefix of the endpoints below the issuer.</summary>
    public string Path { get; set; } = "/oauth";

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(30);

    public TimeSpan CodeLifetime { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Gets or sets how long a user has to sign in and decide.</summary>
    public TimeSpan RequestLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Gets or sets how many requests a caller can send each minute to one group of endpoints.</summary>
    /// <remarks>Metadata and keys, authorization and consent, and token and revocation requests are counted apart.</remarks>
    public int RequestsPerMinute { get; set; } = 60;

    /// <summary>Gets or sets how many tokens one authenticated client can introspect each minute.</summary>
    public int IntrospectionsPerMinute { get; set; } = 600;

    /// <summary>Gets or sets how many clients a caller can register each minute.</summary>
    public int RegistrationsPerMinute { get; set; } = 5;

    /// <summary>Gets or sets whether a client can identify itself with an HTTPS URL to its metadata document.</summary>
    public bool ClientIdMetadataDocuments { get; set; } = true;

    /// <summary>Gets or sets a rule that decides which hosts can serve client metadata documents. Allows every public host by default.</summary>
    public Func<string, bool>? AllowClientHost { get; set; }

    /// <summary>Gets or sets whether anyone can register a client through the registration endpoint.</summary>
    public bool DynamicClientRegistration { get; set; }

    /// <summary>Gets or sets the scopes that clients which registered themselves can request. Allows every scope when null.</summary>
    public IReadOnlyList<string>? SelfRegisteredScopes { get; set; }

    /// <summary>Gets or sets the scopes granted when a client requests none.</summary>
    public IReadOnlyList<string> DefaultScopes { get; set; } = [];

    public IReadOnlyCollection<OAuthScope> Scopes => scopes.Values;

    public IReadOnlyList<OAuthResource> Resources => resources;

    internal Secret? PrivateKey { get; set; }

    /// <summary>Gets or sets the prepared key that other servers may already sign with.</summary>
    internal Secret? NextKey { get; set; }

    internal IReadOnlyList<string> PreviousKeys { get; set; } = [];

    /// <summary>Registers a scope that clients can request.</summary>
    public OAuthOptions Scope(string name, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (!ScopeList.IsValidName(name))
            throw new ArgumentException($"'{name}' is not a valid OAuth scope name.", nameof(name));
        scopes[name] = new OAuthScope(name, description);
        return this;
    }

    /// <summary>Registers an API that this application serves. The first registered resource is the default audience.</summary>
    /// <remarks>The <c>oauth</c> guard picks the resource with the longest path that covers the request path.</remarks>
    public OAuthOptions Resource(string identifier, Uri? metadataUrl = null) => Add(identifier, isLocal: true, metadataUrl);

    /// <summary>Registers an API that another application serves. The <c>oauth</c> guard here never accepts its tokens.</summary>
    public OAuthOptions ExternalResource(string identifier) => Add(identifier, isLocal: false, metadataUrl: null);

    /// <summary>Gets the scopes that the metadata advertises. A client that registers itself can request all of them.</summary>
    internal IEnumerable<string> AdvertisedScopes =>
        (ClientIdMetadataDocuments || DynamicClientRegistration) && SelfRegisteredScopes is { } selfRegistered ? selfRegistered : scopes.Keys;

    internal bool HasScope(string name) => scopes.ContainsKey(name);

    internal OAuthScope? FindScope(string name) => scopes.GetValueOrDefault(name);

    /// <summary>Finds the local resource of a request.</summary>
    /// <remarks>
    /// A client can send the path base in a header when no proxy overwrites it.
    /// Only the issuer path is therefore accepted, and any other path base matches no resource.
    /// </remarks>
    internal OAuthResource? ResourceFor(AuthRequest request) =>
        request.PathBase.Length == 0 || string.Equals(request.PathBase, OAuthResource.PathOf(Issuer), StringComparison.OrdinalIgnoreCase)
            ? ResourceFor(request.PathBase + request.Path)
            : null;

    /// <summary>Finds the local resource with the longest path that covers a public path.</summary>
    internal OAuthResource? ResourceFor(string path) =>
        resources.Where(resource => resource.IsLocal && resource.Covers(path)).MaxBy(resource => resource.Path.Length);

    internal OAuthOptions Validated()
    {
        RequireAddresses();
        RequireRoutes();
        RequirePositiveLimits();
        if (DefaultScopes.Concat(SelfRegisteredScopes ?? []).FirstOrDefault(name => !HasScope(name)) is { } unknown)
            throw new InvalidOperationException($"OAuth scope '{unknown}' is not registered.");
        if (resources.Count == 0)
            Resource(Issuer);
        return this;
    }

    private static bool IsIssuer(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && WebAddress.IsSecure(url)
        && url is { Query.Length: 0, Fragment.Length: 0 } && !value.EndsWith('/', StringComparison.Ordinal);

    private static bool IsLiteralRoute(string path)
    {
        try
        {
            _ = RoutePatternFactory.Parse(OAuthResource.RouteOf(path));
            return true;
        }
        catch (RoutePatternException)
        {
            return false;
        }
    }

    private void RequireAddresses(bool required = true)
    {
        if ((required || Issuer.Length > 0) && !IsIssuer(Issuer))
        {
            throw new InvalidOperationException(
                "The OAuth issuer must be an HTTPS URL without a trailing slash, query, or fragment. Set OAUTH_ISSUER or APP_URL.");
        }

        if ((required || ConsentUrl is not null) && (ConsentUrl is not { IsAbsoluteUri: true, Fragment.Length: 0 } || !WebAddress.IsSecure(ConsentUrl)))
            throw new InvalidOperationException("The OAuth consent URL must be an HTTPS URL without a fragment. Set OAUTH_CONSENT_URL.");
    }

    private void RequireRoutes()
    {
        if (!IsLiteralRoute(OAuthResource.PathOf(Issuer)))
            throw new InvalidOperationException("The OAuth issuer path cannot be used as a route. Remove question marks and empty segments from it.");
        if (!Path.StartsWith('/', StringComparison.Ordinal) || Path.EndsWith('/', StringComparison.Ordinal))
            throw new InvalidOperationException("The OAuth path must start with a slash and must not end with one.");
        if (Path.AsSpan().ContainsAny('{', '}') || !IsLiteralRoute(Path))
            throw new InvalidOperationException("The OAuth path must be plain text without braces, question marks, and empty segments.");
    }

    private void RequirePositiveLimits()
    {
        TimeSpan[] lifetimes = [AccessTokenLifetime, RefreshTokenLifetime, CodeLifetime, RequestLifetime];
        if (lifetimes.Any(lifetime => lifetime <= TimeSpan.Zero) || Math.Min(RequestsPerMinute, Math.Min(IntrospectionsPerMinute, RegistrationsPerMinute)) < 1)
            throw new InvalidOperationException("OAuth lifetimes and request limits must be positive.");
    }

    private OAuthOptions Add(string uri, bool isLocal, Uri? metadataUrl)
    {
        var identifier = OAuthResource.Canonicalize(uri)
            ?? throw new ArgumentException($"'{uri}' is not an HTTPS resource URI without a fragment.", nameof(uri));
        var resource = new OAuthResource(identifier, isLocal, metadataUrl);
        if (resources.Any(other => other.Identifier == identifier
            || (isLocal && other.IsLocal && string.Equals(other.Path, resource.Path, StringComparison.OrdinalIgnoreCase))))
        {
            throw new ArgumentException($"A resource with the path of '{uri}' is already registered.", nameof(uri));
        }

        resources.Add(resource);
        return this;
    }
}
