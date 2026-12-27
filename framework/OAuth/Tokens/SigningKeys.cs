using Larasharp.Framework.Authentication;
using Larasharp.Framework.Support;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Holds the active signing key and the public keys of the next and earlier signing keys.</summary>
internal sealed class SigningKeys
{
    private const int MinGeneratedRsaSize = 3072;

    private SigningKeys(JwtAlgorithm algorithm, JwtSigningKey active, IEnumerable<JwtSigningKey> others)
    {
        Algorithm = algorithm;
        Active = active;
        Others = [.. others.Where(key => key.KeyId != active.KeyId).DistinctBy(key => key.KeyId, StringComparer.Ordinal)];
    }

    internal JwtAlgorithm Algorithm { get; }

    internal JwtSigningKey Active { get; }

    /// <summary>Gets the public keys that verify tokens of other servers and of earlier keys.</summary>
    internal IReadOnlyList<JwtSigningKey> Others { get; }

    internal IEnumerable<JwtSigningKey> All => Others.Prepend(Active);

    internal static SigningKeys Load(OAuthOptions options)
    {
        if (options.PrivateKey is not { IsEmpty: false } secret)
            throw new InvalidOperationException("No OAuth signing key is configured. Run 'oauth:keys' or set OAUTH_PRIVATE_KEY.");
        try
        {
            var active = ReadPrivate(ToPem(secret.Reveal(), "PRIVATE KEY"));
            var others = options.PreviousKeys;
            if (options.NextKey is { IsEmpty: false } next)
                others = [PublicKeyOf(next.Reveal()), .. others];
            return new SigningKeys(
                AlgorithmOf(active), active, others.Select(value => ReadPublic(ToPem(value, "PUBLIC KEY"), active.Kind)));
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or FormatException)
        {
            throw new InvalidOperationException(
                "OAUTH_PRIVATE_KEY, OAUTH_NEXT_KEY, or OAUTH_PREVIOUS_KEYS is invalid. Every key must be an RSA key of at least 2048 bits, or every key must be a P-256 key. Restore the right values, or clear all three and run 'oauth:keys' to start a new set.",
                error);
        }
    }

    /// <summary>Creates a key as single-line PKCS#8, which fits an environment file.</summary>
    /// <param name="successorOf">The private key to replace. The new key has its kind, because one server uses one algorithm.</param>
    internal static string Generate(string? successorOf = null)
    {
        var rsaSize = successorOf is null ? MinGeneratedRsaSize : RsaSize(ToPem(successorOf, "PRIVATE KEY"));
        if (rsaSize is not { } size)
        {
            using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return Convert.ToBase64String(curve.ExportPkcs8PrivateKey());
        }

        using var rsa = RSA.Create(Math.Max(size, MinGeneratedRsaSize));
        return Convert.ToBase64String(rsa.ExportPkcs8PrivateKey());
    }

    /// <summary>Returns the public half of a private key as single-line SubjectPublicKeyInfo.</summary>
    internal static string PublicKeyOf(string privateKey)
    {
        var pem = ToPem(privateKey, "PRIVATE KEY");
        using AsymmetricAlgorithm key = RsaSize(pem) is not null ? RSA.Create() : ECDsa.Create();
        key.ImportFromPem(pem);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>Lists the public members of a JSON Web Key in the lexicographic order that its thumbprint needs.</summary>
    internal static (string Name, string Value)[] PublicMembers(JwtSigningKey key)
    {
        if (key.RsaPublicParameters is { } rsa)
            return [("e", Base64Url.EncodeToString(rsa.Exponent)), ("kty", "RSA"), ("n", Base64Url.EncodeToString(rsa.Modulus))];
        var point = key.EcPublicParameters!.Value.Q;
        return [("crv", "P-256"), ("kty", "EC"), ("x", Base64Url.EncodeToString(point.X)), ("y", Base64Url.EncodeToString(point.Y))];
    }

    private static JwtSigningKey ReadPrivate(string pem)
    {
        var secret = new Secret(pem);
        return RsaSize(pem) is not null
            ? JwtSigningKey.FromRsaPem(secret, keyId: Thumbprint(JwtSigningKey.FromRsaPem(secret)))
            : JwtSigningKey.FromEcdsaPem(secret, keyId: Thumbprint(JwtSigningKey.FromEcdsaPem(secret)));
    }

    private static JwtSigningKey ReadPublic(string pem, JwtKeyKind kind)
    {
        if (kind == JwtKeyKind.Rsa)
            return JwtSigningKey.FromRsaPublicPem(pem, Thumbprint(JwtSigningKey.FromRsaPublicPem(pem)));
        var key = JwtSigningKey.FromEcdsaPublicPem(pem, Thumbprint(JwtSigningKey.FromEcdsaPublicPem(pem)));
        _ = AlgorithmOf(key);
        return key;
    }

    private static JwtAlgorithm AlgorithmOf(JwtSigningKey key)
    {
        if (key.Kind == JwtKeyKind.Rsa)
            return JwtAlgorithm.RS256;
        return JwtAlgorithm.ES256.MatchesEcdsaCurve(key.CurveOid, key.AsymmetricKeySize)
            ? JwtAlgorithm.ES256
            : throw new ArgumentException("Only the P-256 curve is supported.", nameof(key));
    }

    /// <summary>Returns the size of an RSA key in bits, or null for another kind of key.</summary>
    private static int? RsaSize(string pem)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return rsa.KeySize;
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            return null;
        }
    }

    private static string ToPem(string value, string label)
    {
        var text = value.Replace("\\n", "\n", StringComparison.Ordinal).Trim();
        return text.StartsWith("-----BEGIN", StringComparison.Ordinal)
            ? text
            : PemEncoding.WriteString(label, Convert.FromBase64String(text));
    }

    private static string Thumbprint(JwtSigningKey key)
    {
        var members = string.Join(',', PublicMembers(key).Select(member => $"\"{member.Name}\":\"{member.Value}\""));
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes($"{{{members}}}")));
    }
}
