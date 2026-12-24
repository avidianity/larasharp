namespace Larasharp.Framework.OAuth;

/// <summary>Names the grant types that the token endpoint accepts.</summary>
public static class OAuthGrantTypes
{
    public const string AuthorizationCode = "authorization_code";
    public const string RefreshToken = "refresh_token";
    public const string ClientCredentials = "client_credentials";

    internal static readonly string[] All = [AuthorizationCode, RefreshToken, ClientCredentials];
}
