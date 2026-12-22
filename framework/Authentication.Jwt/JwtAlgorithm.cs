namespace Larasharp.Framework.Authentication;

/// <summary>Supported RFC 7515 JWS cryptographic signing algorithms.</summary>
public enum JwtAlgorithm
{
    HS256,
    HS384,
    HS512,
    RS256,
    RS384,
    RS512,
    ES256,
    ES384,
    ES512,
}
