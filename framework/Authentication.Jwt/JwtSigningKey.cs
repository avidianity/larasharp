using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Authentication;

/// <summary>Immutable symmetric, RSA, or ECDSA key material for JWT signing and verification.</summary>
public sealed class JwtSigningKey
{
    private const int AbsoluteMinimumSymmetricBytes = 32;

    private readonly byte[]? symmetricBytes;

    private JwtSigningKey(
        JwtKeyKind kind,
        string? keyId,
        bool canSign,
        byte[]? symmetricBytes,
        Secret? privatePem,
        string? publicPem)
    {
        Kind = kind;
        KeyId = string.IsNullOrWhiteSpace(keyId) ? null : keyId.Trim();
        CanSign = canSign;
        this.symmetricBytes = symmetricBytes;
        PrivatePem = privatePem;
        PublicPem = publicPem;
    }

    public JwtKeyKind Kind { get; }

    public string? KeyId { get; }

    public bool CanSign { get; }

    internal Secret? PrivatePem { get; }

    internal string? PublicPem { get; }

    internal ReadOnlySpan<byte> SymmetricBytes => symmetricBytes;

    public static JwtSigningKey FromSymmetric(Secret secret, string? keyId = null)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var bytes = DecodeSymmetricBytes(secret.Reveal());
        if (bytes.Length < AbsoluteMinimumSymmetricBytes)
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw new ArgumentException(
                $"Symmetric JWT key must be at least {AbsoluteMinimumSymmetricBytes} bytes.",
                nameof(secret));
        }

        return new JwtSigningKey(JwtKeyKind.Symmetric, keyId, canSign: true, bytes, null, null);
    }

    public static JwtSigningKey FromRsaPem(Secret privatePem, string? publicPem = null, string? keyId = null)
    {
        ArgumentNullException.ThrowIfNull(privatePem);
        var normalizedPrivate = NormalizePem(privatePem.Reveal());
        if (normalizedPrivate.Length == 0)
            throw new ArgumentException("RSA private PEM cannot be empty.", nameof(privatePem));

        string resolvedPublic;
        using (var rsa = RSA.Create())
        {
            rsa.ImportFromPem(normalizedPrivate);
            resolvedPublic = string.IsNullOrWhiteSpace(publicPem)
                ? rsa.ExportSubjectPublicKeyInfoPem()
                : ValidateRsaPublicPem(publicPem);
        }

        return new JwtSigningKey(JwtKeyKind.Rsa, keyId, canSign: true, null, new Secret(normalizedPrivate), resolvedPublic);
    }

    public static JwtSigningKey FromRsaPublicPem(string publicPem, string? keyId = null)
    {
        var normalizedPublic = ValidateRsaPublicPem(publicPem);
        return new JwtSigningKey(JwtKeyKind.Rsa, keyId, canSign: false, null, null, normalizedPublic);
    }

    public static JwtSigningKey FromEcdsaPem(Secret privatePem, string? publicPem = null, string? keyId = null)
    {
        ArgumentNullException.ThrowIfNull(privatePem);
        var normalizedPrivate = NormalizePem(privatePem.Reveal());
        if (normalizedPrivate.Length == 0)
            throw new ArgumentException("ECDSA private PEM cannot be empty.", nameof(privatePem));

        string resolvedPublic;
        using (var ecdsa = ECDsa.Create())
        {
            ecdsa.ImportFromPem(normalizedPrivate);
            resolvedPublic = string.IsNullOrWhiteSpace(publicPem)
                ? ecdsa.ExportSubjectPublicKeyInfoPem()
                : ValidateEcdsaPublicPem(publicPem);
        }

        return new JwtSigningKey(JwtKeyKind.Ecdsa, keyId, canSign: true, null, new Secret(normalizedPrivate), resolvedPublic);
    }

    public static JwtSigningKey FromEcdsaPublicPem(string publicPem, string? keyId = null)
    {
        var normalizedPublic = ValidateEcdsaPublicPem(publicPem);
        return new JwtSigningKey(JwtKeyKind.Ecdsa, keyId, canSign: false, null, null, normalizedPublic);
    }

    public override string ToString() => $"JwtSigningKey({Kind}, KeyId={KeyId ?? "none"})";

    internal static byte[] DecodeSymmetricBytes(string raw)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        var trimmed = raw.Trim();

        if (trimmed.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Convert.FromBase64String(trimmed[7..]);
            }
            catch (FormatException error)
            {
                throw new ArgumentException("Symmetric JWT key has invalid base64 encoding.", nameof(raw), error);
            }
        }

        if (trimmed.Length >= 64 && trimmed.Length % 2 == 0 && trimmed.All(char.IsAsciiHexDigit))
            return Convert.FromHexString(trimmed);

        return Encoding.UTF8.GetBytes(trimmed);
    }

    private static string ValidateRsaPublicPem(string publicPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPem);
        var normalized = NormalizePem(publicPem);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(normalized);
        return normalized;
    }

    private static string ValidateEcdsaPublicPem(string publicPem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPem);
        var normalized = NormalizePem(publicPem);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(normalized);
        return normalized;
    }

    private static string NormalizePem(string pem) =>
        pem.Trim().Replace("\\n", "\n", StringComparison.Ordinal);
}
