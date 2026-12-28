using Larasharp.Framework.Encryption;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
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
    internal static IEnumerable<(string Setting, IReadOnlyList<string> Fingerprints)> Of(SettingsStore options, JwtOptions? jwt = null, CellSettings? cell = null)
    {
        var storage = options.Get<StorageOptions>();
        (string Setting, IEnumerable<byte[]> Keys)[] all =
        [
            ("APP_KEY", Texts([options.Get<EncryptionOptions>().Key, .. options.Get<EncryptionOptions>().PreviousKeys])),
            .. JwtKeys(options, jwt),
            ("OAUTH_PRIVATE_KEY", OAuthKeys(cell ?? options.Get<CellSettings>())),
            ("FILESYSTEM_KEY", storage.FileKeyGenerated ? [] : Texts([storage.FileKey])),
            ("BROADCAST_WEBSOCKET_SECRET", Texts([options.Get<BroadcastOptions>().WebSocket.Secret])),
        ];
        return all
            .Select(static item => (item.Setting, Fingerprints: (IReadOnlyList<string>)[.. item.Keys.Select(key => Fingerprint(item.Setting, key)).Distinct(StringComparer.Ordinal)]))
            .Where(static item => item.Fingerprints.Count > 0);
    }

    private static string Fingerprint(string setting, byte[] key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("larasharp cell key " + setting)))[..Length];

    private static IEnumerable<byte[]> Texts(IEnumerable<Secret?> secrets) =>
        secrets.Where(static secret => secret is { IsEmpty: false }).Select(static secret => Encoding.UTF8.GetBytes(secret!.Reveal()));

    private static IEnumerable<(string Setting, IEnumerable<byte[]> Keys)> JwtKeys(SettingsStore options, JwtOptions? registered)
    {
        var jwt = LoadJwt(options, registered);
        if (jwt.SigningKey is null)
            return [];
        return jwt.SigningKey.Kind == JwtKeyKind.Symmetric
            ? [("JWT_SECRET", new[] { jwt.SigningKey }.Concat(jwt.PreviousKeys).Select(static key => key.SymmetricBytes.ToArray()))]
            : [("JWT_PRIVATE_KEY", [PublicKeyOf(jwt.SigningKey)])];
    }

    private static JwtOptions LoadJwt(SettingsStore options, JwtOptions? registered)
    {
        try
        {
            var jwt = registered ?? options.Get<JwtOptions>();
            jwt.Validate();
            return jwt;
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
    internal static List<byte[]> OAuthKeys(CellSettings settings)
    {
        try
        {
            return
            [
                .. new[] { settings.Active, settings.Next }.OfType<Secret>().Select(static key => ReadPublicKey(ToPem(key.Reveal(), "PRIVATE KEY"))),
                .. settings.Previous.Select(static key => ReadPublicKey(ToPem(key.Reveal(), "PUBLIC KEY"))),
            ];
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException or FormatException)
        {
            throw new TenancyException($"{OAuthSettings} is invalid. Correct it in the environment of the cell.", error);
        }
    }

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
