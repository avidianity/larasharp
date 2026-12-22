using System.Collections.Frozen;
using System.Security.Cryptography;

namespace Larasharp.Framework.Authentication;

/// <summary>Helpers for parsing and inspecting <see cref="JwtAlgorithm"/> values.</summary>
public static class JwtAlgorithms
{
    private readonly record struct Spec(string Header, JwtKeyKind Kind, HashAlgorithmName Hash, int MinSymmetricBytes);

    private static readonly FrozenDictionary<JwtAlgorithm, Spec> Specs = new Dictionary<JwtAlgorithm, Spec>
    {
        [JwtAlgorithm.HS256] = new("HS256", JwtKeyKind.Symmetric, HashAlgorithmName.SHA256, 32),
        [JwtAlgorithm.HS384] = new("HS384", JwtKeyKind.Symmetric, HashAlgorithmName.SHA384, 48),
        [JwtAlgorithm.HS512] = new("HS512", JwtKeyKind.Symmetric, HashAlgorithmName.SHA512, 64),
        [JwtAlgorithm.RS256] = new("RS256", JwtKeyKind.Rsa, HashAlgorithmName.SHA256, 0),
        [JwtAlgorithm.RS384] = new("RS384", JwtKeyKind.Rsa, HashAlgorithmName.SHA384, 0),
        [JwtAlgorithm.RS512] = new("RS512", JwtKeyKind.Rsa, HashAlgorithmName.SHA512, 0),
        [JwtAlgorithm.ES256] = new("ES256", JwtKeyKind.Ecdsa, HashAlgorithmName.SHA256, 0),
        [JwtAlgorithm.ES384] = new("ES384", JwtKeyKind.Ecdsa, HashAlgorithmName.SHA384, 0),
        [JwtAlgorithm.ES512] = new("ES512", JwtKeyKind.Ecdsa, HashAlgorithmName.SHA512, 0),
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, JwtAlgorithm> ByName = Specs
        .ToFrozenDictionary(pair => pair.Value.Header, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    public static bool TryParse(string? value, out JwtAlgorithm algorithm)
    {
        if (!string.IsNullOrWhiteSpace(value) && ByName.TryGetValue(value.Trim(), out algorithm))
            return true;

        algorithm = default;
        return false;
    }

    public static JwtAlgorithm Parse(string value) =>
        TryParse(value, out var algorithm)
            ? algorithm
            : throw new ArgumentException($"Unsupported JWT algorithm '{value}'.", nameof(value));

    public static string ToHeaderName(this JwtAlgorithm algorithm) => Lookup(algorithm).Header;

    public static JwtKeyKind KeyKind(this JwtAlgorithm algorithm) => Lookup(algorithm).Kind;

    public static int MinimumSymmetricKeyBytes(this JwtAlgorithm algorithm)
    {
        var min = Lookup(algorithm).MinSymmetricBytes;
        return min > 0
            ? min
            : throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Not a symmetric JWT algorithm.");
    }

    public static HashAlgorithmName HashAlgorithm(this JwtAlgorithm algorithm) => Lookup(algorithm).Hash;

    internal static bool MatchesEcdsaCurve(this JwtAlgorithm algorithm, string? curveOid, int keySize) => algorithm switch
    {
        JwtAlgorithm.ES256 => keySize == 256 && string.Equals(curveOid, ECCurve.NamedCurves.nistP256.Oid.Value, StringComparison.Ordinal),
        JwtAlgorithm.ES384 => keySize == 384 && string.Equals(curveOid, ECCurve.NamedCurves.nistP384.Oid.Value, StringComparison.Ordinal),
        JwtAlgorithm.ES512 => keySize == 521 && string.Equals(curveOid, ECCurve.NamedCurves.nistP521.Oid.Value, StringComparison.Ordinal),
        _ => false,
    };

    private static Spec Lookup(JwtAlgorithm algorithm) =>
        Specs.TryGetValue(algorithm, out var spec)
            ? spec
            : throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported JWT algorithm.");
}
