namespace Larasharp.Framework.Authentication;

/// <summary>Cryptographic key family used by a <see cref="JwtSigningKey"/>.</summary>
public enum JwtKeyKind
{
    Symmetric,
    Rsa,
    Ecdsa,
}
