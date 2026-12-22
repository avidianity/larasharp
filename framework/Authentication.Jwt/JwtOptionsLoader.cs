using System.Globalization;
using System.Security.Cryptography;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Authentication;

/// <summary>Loads and validates <see cref="JwtOptions"/> from environment settings or configuration repositories.</summary>
public static class JwtOptionsLoader
{
    private static readonly string[] KnownKeys =
    [
        "JWT_ALGORITHM", "JWT_SECRET", "JWT_PREVIOUS_SECRETS", "JWT_PRIVATE_KEY", "JWT_PUBLIC_KEY",
        "JWT_KEY_ID", "JWT_ISSUER", "JWT_AUDIENCE", "JWT_TTL_MINUTES", "JWT_REFRESH_TTL_MINUTES",
        "JWT_LEEWAY_SECONDS", "JWT_COOKIE_NAME",
    ];

    public static JwtOptions Load(ApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Load(options.Raw);
    }

    public static JwtOptions Load(IConfigRepository config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in KnownKeys)
        {
            if (config.Has(key))
                values[key] = config.String(key);
        }

        return Load(values);
    }

    public static JwtOptions Load(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var algorithm = ReadAlgorithm(values);
        var keyId = Optional(values, "JWT_KEY_ID");
        var signingKey = ReadSigningKey(values, algorithm, keyId);
        var previousKeys = ReadPreviousKeys(values, algorithm);
        var accessTtl = TimeSpan.FromMinutes(ReadPositiveInt(values, "JWT_TTL_MINUTES", fallback: 60));
        var refreshTtl = TimeSpan.FromMinutes(ReadPositiveInt(values, "JWT_REFRESH_TTL_MINUTES", fallback: 20160));
        var leeway = TimeSpan.FromSeconds(ReadNonNegativeInt(values, "JWT_LEEWAY_SECONDS", fallback: 0));

        return new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = signingKey,
            PreviousKeys = previousKeys,
            Issuer = Optional(values, "JWT_ISSUER"),
            Audience = Optional(values, "JWT_AUDIENCE"),
            AccessTokenTtl = accessTtl,
            RefreshTokenTtl = refreshTtl,
            Leeway = leeway,
            CookieName = Optional(values, "JWT_COOKIE_NAME"),
        };
    }

    private static JwtAlgorithm ReadAlgorithm(IReadOnlyDictionary<string, string> values)
    {
        var raw = Optional(values, "JWT_ALGORITHM");
        if (raw is null)
            return JwtAlgorithm.HS256;
        return JwtAlgorithms.TryParse(raw, out var algorithm)
            ? algorithm
            : throw new InvalidDataException("JWT_ALGORITHM");
    }

    private static JwtSigningKey? ReadSigningKey(
        IReadOnlyDictionary<string, string> values,
        JwtAlgorithm algorithm,
        string? keyId)
    {
        var secret = Optional(values, "JWT_SECRET");
        var privatePem = Optional(values, "JWT_PRIVATE_KEY");
        var publicPem = Optional(values, "JWT_PUBLIC_KEY");

        if (algorithm.KeyKind() == JwtKeyKind.Symmetric)
        {
            if (privatePem is not null)
                throw new InvalidDataException("JWT_PRIVATE_KEY");
            return secret is null ? null : CreateSymmetricKey(secret, algorithm, keyId, "JWT_SECRET");
        }

        if (secret is not null && privatePem is null && publicPem is null)
            throw new InvalidDataException("JWT_SECRET");

        if (privatePem is not null)
            return CreateAsymmetricPrivateKey(algorithm, privatePem, publicPem, keyId);
        if (publicPem is not null)
            return CreateAsymmetricPublicKey(algorithm, publicPem, keyId);

        return null;
    }

    private static JwtSigningKey[] ReadPreviousKeys(IReadOnlyDictionary<string, string> values, JwtAlgorithm algorithm)
    {
        var raw = Optional(values, "JWT_PREVIOUS_SECRETS");
        if (raw is null)
            return [];

        if (algorithm.KeyKind() != JwtKeyKind.Symmetric)
            throw new InvalidDataException("JWT_PREVIOUS_SECRETS");

        var entries = raw.Split(',', StringSplitOptions.TrimEntries);
        var keys = new JwtSigningKey[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Length == 0)
                throw new InvalidDataException("JWT_PREVIOUS_SECRETS");
            keys[i] = CreateSymmetricKey(entries[i], algorithm, keyId: null, "JWT_PREVIOUS_SECRETS");
        }

        return keys;
    }

    private static JwtSigningKey CreateSymmetricKey(string raw, JwtAlgorithm algorithm, string? keyId, string setting)
    {
        try
        {
            var key = JwtSigningKey.FromSymmetric(new Secret(raw), keyId);
            if (key.SymmetricBytes.Length < algorithm.MinimumSymmetricKeyBytes())
                throw new InvalidDataException(setting);
            return key;
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(setting, error);
        }
    }

    private static JwtSigningKey CreateAsymmetricPrivateKey(
        JwtAlgorithm algorithm,
        string privatePem,
        string? publicPem,
        string? keyId)
    {
        try
        {
            var key = algorithm.KeyKind() == JwtKeyKind.Rsa
                ? JwtSigningKey.FromRsaPem(new Secret(privatePem), publicPem, keyId)
                : JwtSigningKey.FromEcdsaPem(new Secret(privatePem), publicPem, keyId);
            if (key.Kind == JwtKeyKind.Ecdsa && !algorithm.MatchesEcdsaCurve(key.CurveOid, key.AsymmetricKeySize))
                throw new InvalidDataException("JWT_PRIVATE_KEY");
            return key;
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            throw new InvalidDataException("JWT_PRIVATE_KEY", error);
        }
    }

    private static JwtSigningKey CreateAsymmetricPublicKey(JwtAlgorithm algorithm, string publicPem, string? keyId)
    {
        try
        {
            var key = algorithm.KeyKind() == JwtKeyKind.Rsa
                ? JwtSigningKey.FromRsaPublicPem(publicPem, keyId)
                : JwtSigningKey.FromEcdsaPublicPem(publicPem, keyId);
            if (key.Kind == JwtKeyKind.Ecdsa && !algorithm.MatchesEcdsaCurve(key.CurveOid, key.AsymmetricKeySize))
                throw new InvalidDataException("JWT_PUBLIC_KEY");
            return key;
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            throw new InvalidDataException("JWT_PUBLIC_KEY", error);
        }
    }

    private static int ReadPositiveInt(IReadOnlyDictionary<string, string> values, string key, int fallback)
    {
        var raw = Optional(values, key);
        if (raw is null)
            return fallback;
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : throw new InvalidDataException(key);
    }

    private static int ReadNonNegativeInt(IReadOnlyDictionary<string, string> values, string key, int fallback)
    {
        var raw = Optional(values, key);
        if (raw is null)
            return fallback;
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
            ? parsed
            : throw new InvalidDataException(key);
    }

    private static string? Optional(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : null;
}
