using Larasharp.Framework.Http;

namespace Larasharp.Framework.OAuth;

/// <summary>Names the rate limiters of the endpoint groups, so heavy use of one group never blocks another.</summary>
public static class OAuthLimiters
{
    /// <summary>Limits metadata and key requests.</summary>
    public const string Discovery = "oauth-discovery";

    /// <summary>Limits authorization and consent requests.</summary>
    public const string Authorization = "oauth-authorization";

    /// <summary>Limits token and revocation requests.</summary>
    public const string Token = "oauth-token";

    /// <summary>Limits introspection requests of one caller before the client is known.</summary>
    public const string Introspection = "oauth-introspection";

    /// <summary>Limits client registrations.</summary>
    public const string Registration = "oauth-registration";

    /// <summary>Limits introspection requests of one authenticated client.</summary>
    internal const string IntrospectionClient = "oauth-introspection-client";

    /// <summary>Lets several clients behind one address use their own limits, and still bounds guesses from that address.</summary>
    private const int ClientsPerAddress = 10;

    internal static void Configure(HttpOptions http, OAuthOptions options)
    {
        foreach (var name in new[] { Discovery, Authorization, Token })
            http.RateLimits[name] = options.RequestsPerMinute;
        http.RateLimits[Introspection] = (int)Math.Min(int.MaxValue, (long)options.IntrospectionsPerMinute * ClientsPerAddress);
        http.RateLimits[Registration] = options.RegistrationsPerMinute;
    }
}
