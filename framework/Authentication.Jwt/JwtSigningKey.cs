using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Authentication;

/// <summary>Immutable symmetric, RSA, or ECDSA key material for JWT signing and verification.</summary>
public sealed class JwtSigningKey
{
    private const int AbsoluteMinimumSymmetricBytes = 32;
    private const int MinimumRsaKeyBits = 2048;

    private readonly byte[]? symmetricBytes;

    private JwtSigningKey(
        JwtKeyKind kind,
        string? keyId,
        bool canSign,
        byte[]? symmetricBytes = null,
        RSAParameters? rsaPrivateParameters = null,
        RSAParameters? rsaPublicParameters = null,
        ECParameters? ecPrivateParameters = null,
        ECParameters? ecPublicParameters = null,
        int asymmetricKeySize = 0,
        string? curveOid = null)
    {
        Kind = kind;
        KeyId = string.IsNullOrWhiteSpace(keyId) ? null : keyId.Trim();
        CanSign = canSign;
        this.symmetricBytes = symmetricBytes;
        RsaPrivateParameters = rsaPrivateParameters;
        RsaPublicParameters = rsaPublicParameters;
        EcPrivateParameters = ecPrivateParameters;
        EcPublicParameters = ecPublicParameters;
        AsymmetricKeySize = asymmetricKeySize;
        CurveOid = curveOid;
    }

    public JwtKeyKind Kind { get; }

    public string? KeyId { get; }

    public bool CanSign { get; }

    internal RSAParameters? RsaPrivateParameters { get; }

    internal RSAParameters? RsaPublicParameters { get; }

    internal ECParameters? EcPrivateParameters { get; }

    internal ECParameters? EcPublicParameters { get; }

    internal int AsymmetricKeySize { get; }

    internal string? CurveOid { get; }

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

        return new JwtSigningKey(JwtKeyKind.Symmetric, keyId, canSign: true, symmetricBytes: bytes);
    }

    public static JwtSigningKey FromRsaPem(Secret privatePem, string? publicPem = null, string? keyId = null)
    {
        var normalizedPrivate = RequirePrivatePem(privatePem, "RSA", nameof(privatePem));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(normalizedPrivate);
        ValidateRsaKeySize(rsa, nameof(privatePem));
        var privateParameters = rsa.ExportParameters(includePrivateParameters: true);
        var publicParameters = rsa.ExportParameters(includePrivateParameters: false);

        if (!string.IsNullOrWhiteSpace(publicPem))
            VerifyMatchingRsaPublicPem(rsa, publicPem);

        return new JwtSigningKey(
            JwtKeyKind.Rsa,
            keyId,
            canSign: true,
            rsaPrivateParameters: privateParameters,
            rsaPublicParameters: publicParameters,
            asymmetricKeySize: rsa.KeySize);
    }

    public static JwtSigningKey FromRsaPublicPem(string publicPem, string? keyId = null)
    {
        using var rsa = ImportValidatedRsaPublicPem(publicPem);
        return new JwtSigningKey(
            JwtKeyKind.Rsa,
            keyId,
            canSign: false,
            rsaPublicParameters: rsa.ExportParameters(includePrivateParameters: false),
            asymmetricKeySize: rsa.KeySize);
    }

    public static JwtSigningKey FromEcdsaPem(Secret privatePem, string? publicPem = null, string? keyId = null)
    {
        var normalizedPrivate = RequirePrivatePem(privatePem, "ECDSA", nameof(privatePem));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(normalizedPrivate);
        var privateParameters = ecdsa.ExportParameters(includePrivateParameters: true);
        var publicParameters = ecdsa.ExportParameters(includePrivateParameters: false);

        if (!string.IsNullOrWhiteSpace(publicPem))
            VerifyMatchingEcdsaPublicPem(ecdsa, publicPem);

        return new JwtSigningKey(
            JwtKeyKind.Ecdsa,
            keyId,
            canSign: true,
            ecPrivateParameters: privateParameters,
            ecPublicParameters: publicParameters,
            asymmetricKeySize: ecdsa.KeySize,
            curveOid: publicParameters.Curve.Oid?.Value);
    }

    public static JwtSigningKey FromEcdsaPublicPem(string publicPem, string? keyId = null)
    {
        using var ecdsa = ImportValidatedEcdsaPublicPem(publicPem);
        var publicParameters = ecdsa.ExportParameters(includePrivateParameters: false);
        return new JwtSigningKey(
            JwtKeyKind.Ecdsa,
            keyId,
            canSign: false,
            ecPublicParameters: publicParameters,
            asymmetricKeySize: ecdsa.KeySize,
            curveOid: publicParameters.Curve.Oid?.Value);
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

    private static RSA ImportValidatedRsaPublicPem(string publicPem)
    {
        var normalized = ValidatePublicPemEnvelope(publicPem, allowRsaPkcs1: true);
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(normalized);
            ValidateRsaKeySize(rsa, nameof(publicPem));
            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    private static ECDsa ImportValidatedEcdsaPublicPem(string publicPem)
    {
        var normalized = ValidatePublicPemEnvelope(publicPem, allowRsaPkcs1: false);
        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(normalized);
            return ecdsa;
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
    }

    private static void VerifyMatchingRsaPublicPem(RSA privateKey, string publicPem)
    {
        using var publicKey = ImportValidatedRsaPublicPem(publicPem);
        if (!privateKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(publicKey.ExportSubjectPublicKeyInfo()))
            throw new ArgumentException("RSA public PEM does not match the provided private PEM.", nameof(publicPem));
    }

    private static void VerifyMatchingEcdsaPublicPem(ECDsa privateKey, string publicPem)
    {
        using var publicKey = ImportValidatedEcdsaPublicPem(publicPem);
        if (!privateKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(publicKey.ExportSubjectPublicKeyInfo()))
            throw new ArgumentException("ECDSA public PEM does not match the provided private PEM.", nameof(publicPem));
    }

    private static void ValidateRsaKeySize(RSA rsa, string paramName)
    {
        if (rsa.KeySize < MinimumRsaKeyBits)
            throw new ArgumentException($"RSA JWT key must be at least {MinimumRsaKeyBits} bits.", paramName);
    }

    private static string ValidatePublicPemEnvelope(string publicPem, bool allowRsaPkcs1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicPem);
        var normalized = NormalizePem(publicPem);
        if (!PemEncoding.TryFind(normalized, out var fields))
            throw new ArgumentException("Public key PEM is malformed.", nameof(publicPem));

        var label = normalized.AsSpan(fields.Label);
        var isPublic = label.SequenceEqual("PUBLIC KEY")
            || (allowRsaPkcs1 && label.SequenceEqual("RSA PUBLIC KEY"));
        if (!isPublic)
            throw new ArgumentException("Public key PEM must not contain private key material.", nameof(publicPem));

        if (PemEncoding.TryFind(normalized.AsSpan(fields.Location.End), out _))
            throw new ArgumentException("Public key PEM must contain a single public key block.", nameof(publicPem));

        return normalized;
    }

    private static string RequirePrivatePem(Secret privatePem, string algorithmLabel, string paramName)
    {
        ArgumentNullException.ThrowIfNull(privatePem, paramName);
        var normalized = NormalizePem(privatePem.Reveal());
        if (normalized.Length == 0)
            throw new ArgumentException($"{algorithmLabel} private PEM cannot be empty.", paramName);
        return normalized;
    }

    private static string NormalizePem(string pem) =>
        pem.Trim().Replace("\\n", "\n", StringComparison.Ordinal);
}
