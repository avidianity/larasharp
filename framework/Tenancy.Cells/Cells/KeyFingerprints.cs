using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Identifies the keys of an installation without revealing them. Two cells with the same key report the same fingerprint.</summary>
internal static class KeyFingerprints
{
    private const int Length = 32;
    private const string OAuthSettings = "OAUTH_PRIVATE_KEY, OAUTH_NEXT_KEY, or OAUTH_PREVIOUS_KEYS";

    /// <summary>Lists the keys of each setting that has any, with the current key first.</summary>
    internal static IEnumerable<(string Setting, IReadOnlyList<string> Fingerprints)> Of(ApplicationOptions options)
    {
        (string Setting, IEnumerable<byte[]> Keys)[] all =
        [
            ("APP_KEY", Texts([options.Encryption.Key, .. options.Encryption.PreviousKeys])),
            .. JwtKeys(options),
            ("OAUTH_PRIVATE_KEY", OAuthKeys(options.Raw)),
            ("FILESYSTEM_KEY", options.FileKeyGenerated ? [] : Texts([options.FileKey])),
            ("BROADCAST_WEBSOCKET_SECRET", Texts([options.Broadcast.WebSocket.Secret])),
        ];
        return all
            .Select(static item => (item.Setting, Fingerprints: (IReadOnlyList<string>)[.. item.Keys.Select(key => Fingerprint(item.Setting, key)).Distinct(StringComparer.Ordinal)]))
            .Where(static item => item.Fingerprints.Count > 0);
    }

    private static string Fingerprint(string setting, byte[] key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("larasharp cell key " + setting)))[..Length];

    private static IEnumerable<byte[]> Texts(IEnumerable<Secret?> secrets) =>
        secrets.Where(static secret => secret is { IsEmpty: false }).Select(static secret => Encoding.UTF8.GetBytes(secret!.Reveal()));

    private static IEnumerable<(string Setting, IEnumerable<byte[]> Keys)> JwtKeys(ApplicationOptions options)
    {
        var jwt = LoadJwt(options);
        if (jwt.SigningKey is null)
            return [];
        return jwt.SigningKey.Kind == JwtKeyKind.Symmetric
            ? [("JWT_SECRET", new[] { jwt.SigningKey }.Concat(jwt.PreviousKeys).Select(static key => key.SymmetricBytes.ToArray()))]
            : [("JWT_PRIVATE_KEY", [PublicKeyOf(jwt.SigningKey)])];
    }

    private static JwtOptions LoadJwt(ApplicationOptions options)
    {
        try
        {
            return JwtOptionsLoader.Load(options);
        }
        catch (InvalidDataException error)
        {
            throw new TenancyException($"{SettingsError.Describe(error, "is invalid.")} Correct it in the environment of the cell.", error);
        }
    }

    private static byte[] PublicKeyOf(JwtSigningKey key)
    {
        using AsymmetricAlgorithm algorithm = key.RsaPublicParameters is { } rsa ? RSA.Create(rsa) : ECDsa.Create(key.EcPublicParameters!.Value);
        return algorithm.ExportSubjectPublicKeyInfo();
    }

    /// <summary>The OAuth package is optional, so its settings are read here.</summary>
    private static List<byte[]> OAuthKeys(IReadOnlyDictionary<string, string> settings)
    {
        try
        {
            return
            [
                .. Values(settings, "OAUTH_PRIVATE_KEY").Concat(Values(settings, "OAUTH_NEXT_KEY")).Select(static key => ReadPublicKey(ToPem(key, "PRIVATE KEY"))),
                .. Values(settings, "OAUTH_PREVIOUS_KEYS").SelectMany(static keys => keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    .Select(static key => ReadPublicKey(ToPem(key, "PUBLIC KEY"))),
            ];
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or FormatException)
        {
            throw new TenancyException($"{OAuthSettings} is invalid. Correct it in the environment of the cell.", error);
        }
    }

    private static IEnumerable<string> Values(IReadOnlyDictionary<string, string> settings, string name) =>
        settings.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? [value] : [];

    private static string ToPem(string value, string label)
    {
        var text = value.Replace("\\n", "\n", StringComparison.Ordinal).Trim();
        return text.StartsWith("-----BEGIN", StringComparison.Ordinal) ? text : PemEncoding.WriteString(label, Convert.FromBase64String(text));
    }

    private static byte[] ReadPublicKey(string pem)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return rsa.ExportSubjectPublicKeyInfo();
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            using var curve = ECDsa.Create();
            curve.ImportFromPem(pem);
            return curve.ExportSubjectPublicKeyInfo();
        }
    }
}
