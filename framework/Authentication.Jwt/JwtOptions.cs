using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;
using System.Security.Cryptography;

namespace Larasharp.Framework.Authentication;

/// <summary>Configuration options for JWT creation, validation, key rotation, and extraction.</summary>
public sealed record JwtOptions : ISettings<JwtOptions>
{
    public const string DefaultHeaderType = "JWT";

    public JwtAlgorithm Algorithm { get; init; } = JwtAlgorithm.HS256;

    public JwtSigningKey? SigningKey { get; init; }

    public IReadOnlyList<JwtSigningKey> PreviousKeys { get; init; } = [];

    public string? Issuer { get; init; }

    public string? Audience { get; init; }

    public TimeSpan AccessTokenTtl { get; init; } = TimeSpan.FromMinutes(60);

    public TimeSpan RefreshTokenTtl { get; init; } = TimeSpan.FromDays(14);

    public TimeSpan Leeway { get; init; } = TimeSpan.Zero;

    public bool RequireExpiration { get; init; } = true;

    /// <summary>Gets the <c>typ</c> header written to new tokens and required on validated tokens.</summary>
    /// <remarks>Tokens without a <c>typ</c> header are accepted only for the default <c>JWT</c> type.</remarks>
    public string HeaderType { get; init; } = DefaultHeaderType;

    public string? CookieName { get; init; }

    public static string Section => "jwt";

    public static JwtOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var algorithm = ReadAlgorithm(env);
        return new JwtOptions
        {
            Algorithm = algorithm,
            SigningKey = ReadSigningKey(env, algorithm, env.OptionalString("JWT_KEY_ID")),
            PreviousKeys = ReadPreviousKeys(env, algorithm),
            Issuer = env.OptionalString("JWT_ISSUER"),
            Audience = env.OptionalString("JWT_AUDIENCE"),
            AccessTokenTtl = TimeSpan.FromMinutes(MinutesOrSeconds(env, "JWT_TTL_MINUTES", 60)),
            RefreshTokenTtl = TimeSpan.FromMinutes(MinutesOrSeconds(env, "JWT_REFRESH_TTL_MINUTES", 20160)),
            Leeway = TimeSpan.FromSeconds(MinutesOrSeconds(env, "JWT_LEEWAY_SECONDS", 0)),
            CookieName = env.OptionalString("JWT_COOKIE_NAME"),
        };
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.GetService<JwtOptions>() ?? this;
        options.Validate();
        if (options.SigningKey is null && string.Equals(services.GetService<AuthOptions>()?.Guard, "jwt", StringComparison.OrdinalIgnoreCase))
            throw SettingsError.Missing(options.Algorithm.KeyKind() == JwtKeyKind.Symmetric ? "JWT_SECRET" : "JWT_PRIVATE_KEY or JWT_PUBLIC_KEY");
    }

    internal void Validate()
    {
        if (AccessTokenTtl <= TimeSpan.Zero)
            throw SettingsError.Of("JWT_TTL_MINUTES", "must be positive.");
        if (RefreshTokenTtl <= TimeSpan.Zero)
            throw SettingsError.Of("JWT_REFRESH_TTL_MINUTES", "must be positive.");
        if (Leeway < TimeSpan.Zero)
            throw SettingsError.Of("JWT_LEEWAY_SECONDS", "must not be negative.");
        if (SigningKey is not null)
            CheckKey(SigningKey, SigningKey.Kind == JwtKeyKind.Symmetric ? "JWT_SECRET" : SigningKey.CanSign ? "JWT_PRIVATE_KEY" : "JWT_PUBLIC_KEY");
        foreach (var key in PreviousKeys)
            CheckKey(key, "JWT_PREVIOUS_SECRETS");
    }

    private void CheckKey(JwtSigningKey key, string setting)
    {
        if (key.Kind != Algorithm.KeyKind()
            || (key.Kind == JwtKeyKind.Symmetric && key.SymmetricBytes.Length < Algorithm.MinimumSymmetricKeyBytes())
            || (key.Kind == JwtKeyKind.Ecdsa && !Algorithm.MatchesEcdsaCurve(key.CurveOid, key.AsymmetricKeySize)))
            throw new InvalidDataException(setting);
    }

    private static int MinutesOrSeconds(Env env, string name, int fallback)
    {
        if (env.OptionalString(name) is ['+' or '-', ..])
            throw new InvalidDataException(name);
        return env.Int(name, fallback);
    }

    private static JwtAlgorithm ReadAlgorithm(Env env)
    {
        var raw = env.OptionalString("JWT_ALGORITHM");
        if (raw is null)
            return JwtAlgorithm.HS256;
        return JwtAlgorithms.TryParse(raw, out var algorithm)
            ? algorithm
            : throw new InvalidDataException("JWT_ALGORITHM");
    }

    private static JwtSigningKey? ReadSigningKey(
        Env env,
        JwtAlgorithm algorithm,
        string? keyId)
    {
        var secret = env.OptionalSecret("JWT_SECRET");
        var privatePem = env.OptionalSecret("JWT_PRIVATE_KEY");
        var publicPem = env.OptionalSecret("JWT_PUBLIC_KEY")?.Reveal();

        if (algorithm.KeyKind() == JwtKeyKind.Symmetric)
        {
            if (privatePem is not null)
                throw new InvalidDataException("JWT_PRIVATE_KEY");
            if (publicPem is not null)
                throw new InvalidDataException("JWT_PUBLIC_KEY");
            return secret is null ? null : CreateSymmetricKey(secret, keyId, "JWT_SECRET");
        }

        if (secret is not null && privatePem is null && publicPem is null)
            throw new InvalidDataException("JWT_SECRET");

        if (privatePem is not null)
            return CreateAsymmetricPrivateKey(algorithm, privatePem, publicPem, keyId);
        if (publicPem is not null)
            return CreateAsymmetricPublicKey(algorithm, publicPem, keyId);

        return null;
    }

    private static JwtSigningKey[] ReadPreviousKeys(Env env, JwtAlgorithm algorithm)
    {
        var entries = env.SecretList("JWT_PREVIOUS_SECRETS", keepEmpty: true);
        if (entries.Count == 0)
            return [];

        if (algorithm.KeyKind() != JwtKeyKind.Symmetric)
            throw new InvalidDataException("JWT_PREVIOUS_SECRETS");

        var keys = new JwtSigningKey[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].IsEmpty)
                throw new InvalidDataException("JWT_PREVIOUS_SECRETS");
            keys[i] = CreateSymmetricKey(entries[i], keyId: null, "JWT_PREVIOUS_SECRETS");
        }

        return keys;
    }

    private static JwtSigningKey CreateSymmetricKey(Secret raw, string? keyId, string setting)
    {
        try
        {
            return JwtSigningKey.FromSymmetric(raw, keyId);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException(setting, error);
        }
    }

    private static JwtSigningKey CreateAsymmetricPrivateKey(
        JwtAlgorithm algorithm,
        Secret privatePem,
        string? publicPem,
        string? keyId)
    {
        try
        {
            return algorithm.KeyKind() == JwtKeyKind.Rsa
                ? JwtSigningKey.FromRsaPem(privatePem, publicPem, keyId)
                : JwtSigningKey.FromEcdsaPem(privatePem, publicPem, keyId);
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
            return algorithm.KeyKind() == JwtKeyKind.Rsa
                ? JwtSigningKey.FromRsaPublicPem(publicPem, keyId)
                : JwtSigningKey.FromEcdsaPublicPem(publicPem, keyId);
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            throw new InvalidDataException("JWT_PUBLIC_KEY", error);
        }
    }
}
