using Larasharp.Framework.Authentication;
using Larasharp.Framework.Support;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Holds the active signing key and the public keys of earlier signing keys.</summary>
internal sealed class SigningKeys
{
    private SigningKeys(JwtAlgorithm algorithm, JwtSigningKey active, JwtSigningKey[] previous)
    {
        Algorithm = algorithm;
        Active = active;
        Previous = previous;
    }

    internal JwtAlgorithm Algorithm { get; }

    internal JwtSigningKey Active { get; }

    internal IReadOnlyList<JwtSigningKey> Previous { get; }

    internal IEnumerable<JwtSigningKey> All => Previous.Prepend(Active);

    internal static SigningKeys Load(OAuthOptions options)
    {
        if (options.PrivateKey is not { IsEmpty: false } secret)
            throw new InvalidOperationException("No OAuth signing key is configured. Run 'oauth:keys' or set OAUTH_PRIVATE_KEY.");
        try
        {
            var active = ReadPrivate(ToPem(secret.Reveal(), "PRIVATE KEY"));
            var previous = options.PreviousKeys.Select(value => ReadPublic(ToPem(value, "PUBLIC KEY"), active.Kind)).ToArray();
            return new SigningKeys(AlgorithmOf(active), active, previous);
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or FormatException)
        {
            throw new InvalidOperationException(
                "OAUTH_PRIVATE_KEY or OAUTH_PREVIOUS_KEYS is invalid. Every key must be an RSA key of at least 2048 bits, or every key must be a P-256 key.",
                error);
        }
    }

    /// <summary>Creates an RSA key as single-line PKCS#8, which fits an environment file.</summary>
    internal static string Generate()
    {
        using var rsa = RSA.Create(3072);
        return Convert.ToBase64String(rsa.ExportPkcs8PrivateKey());
    }

    /// <summary>Returns the public half of a private key as single-line SubjectPublicKeyInfo.</summary>
    internal static string PublicKeyOf(string privateKey)
    {
        var pem = ToPem(privateKey, "PRIVATE KEY");
        using AsymmetricAlgorithm key = IsRsa(pem) ? RSA.Create() : ECDsa.Create();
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
        return IsRsa(pem)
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

    private static bool IsRsa(string pem)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            return false;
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
