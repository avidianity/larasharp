using System.Security.Cryptography;

namespace Larasharp.Framework.Authentication;

/// <summary>RFC 7515 Base64Url encoding and JWS signing/verification primitives built on System.Security.Cryptography.</summary>
internal static class JwtCrypto
{
    internal static string Base64UrlEncode(ReadOnlySpan<byte> bytes)
    {
        var encoded = Convert.ToBase64String(bytes);
        return encoded.TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static bool TryBase64UrlDecode(string segment, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(segment) || segment.Length % 4 == 1 || HasInvalidBase64UrlChar(segment))
            return false;

        var padded = PadBase64(segment.Replace('-', '+').Replace('_', '/'));
        try
        {
            var decoded = Convert.FromBase64String(padded);
            if (!string.Equals(Base64UrlEncode(decoded), segment, StringComparison.Ordinal))
                return false;
            bytes = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool HasInvalidBase64UrlChar(string segment)
    {
        foreach (var ch in segment)
        {
            if (ch is '+' or '/' or '=' || char.IsWhiteSpace(ch))
                return true;
        }

        return false;
    }

    private static string PadBase64(string value) => (value.Length % 4) switch
    {
        2 => value + "==",
        3 => value + "=",
        _ => value,
    };

    internal static byte[] Sign(JwtAlgorithm algorithm, JwtSigningKey key, ReadOnlySpan<byte> signingInput)
    {
        if (!key.CanSign)
            throw new InvalidOperationException("Configured JWT key does not contain private signing material.");
        if (key.Kind != algorithm.KeyKind())
            throw new InvalidOperationException($"JWT key kind '{key.Kind}' does not match algorithm '{algorithm.ToHeaderName()}'.");

        return key.Kind switch
        {
            JwtKeyKind.Symmetric => SignHmac(algorithm, key.SymmetricBytes, signingInput),
            JwtKeyKind.Rsa => SignRsa(algorithm, key.RsaPrivateParameters!.Value, signingInput),
            _ => SignEcdsa(algorithm, key, signingInput),
        };
    }

    internal static bool Verify(
        JwtAlgorithm algorithm,
        JwtSigningKey key,
        ReadOnlySpan<byte> signingInput,
        ReadOnlySpan<byte> signature)
    {
        if (key.Kind != algorithm.KeyKind())
            return false;

        return key.Kind switch
        {
            JwtKeyKind.Symmetric => VerifyHmac(algorithm, key.SymmetricBytes, signingInput, signature),
            JwtKeyKind.Rsa => VerifyRsa(algorithm, key.RsaPublicParameters!.Value, signingInput, signature),
            _ => VerifyEcdsa(algorithm, key, signingInput, signature),
        };
    }

    private static byte[] SignHmac(JwtAlgorithm algorithm, ReadOnlySpan<byte> keyBytes, ReadOnlySpan<byte> signingInput)
    {
        var minimum = algorithm.MinimumSymmetricKeyBytes();
        if (keyBytes.Length < minimum)
        {
            throw new InvalidOperationException(
                $"Algorithm '{algorithm.ToHeaderName()}' requires a symmetric key of at least {minimum} bytes.");
        }

        return algorithm switch
        {
            JwtAlgorithm.HS256 => HMACSHA256.HashData(keyBytes, signingInput),
            JwtAlgorithm.HS384 => HMACSHA384.HashData(keyBytes, signingInput),
            _ => HMACSHA512.HashData(keyBytes, signingInput),
        };
    }

    private static bool VerifyHmac(
        JwtAlgorithm algorithm,
        ReadOnlySpan<byte> keyBytes,
        ReadOnlySpan<byte> signingInput,
        ReadOnlySpan<byte> signature)
    {
        if (keyBytes.Length < algorithm.MinimumSymmetricKeyBytes())
            return false;

        var expected = SignHmac(algorithm, keyBytes, signingInput);
        return CryptographicOperations.FixedTimeEquals(expected, signature);
    }

    private static byte[] SignRsa(JwtAlgorithm algorithm, RSAParameters privateParameters, ReadOnlySpan<byte> signingInput)
    {
        using var rsa = RSA.Create(privateParameters);
        return rsa.SignData(signingInput, algorithm.HashAlgorithm(), RSASignaturePadding.Pkcs1);
    }

    private static bool VerifyRsa(
        JwtAlgorithm algorithm,
        RSAParameters publicParameters,
        ReadOnlySpan<byte> signingInput,
        ReadOnlySpan<byte> signature)
    {
        try
        {
            using var rsa = RSA.Create(publicParameters);
            return rsa.VerifyData(signingInput, signature, algorithm.HashAlgorithm(), RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static byte[] SignEcdsa(JwtAlgorithm algorithm, JwtSigningKey key, ReadOnlySpan<byte> signingInput)
    {
        if (!algorithm.MatchesEcdsaCurve(key.CurveOid, key.AsymmetricKeySize))
            throw new InvalidOperationException($"ECDSA key curve does not match algorithm '{algorithm.ToHeaderName()}'.");

        using var ecdsa = ECDsa.Create(key.EcPrivateParameters!.Value);
        return ecdsa.SignData(signingInput, algorithm.HashAlgorithm(), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static bool VerifyEcdsa(
        JwtAlgorithm algorithm,
        JwtSigningKey key,
        ReadOnlySpan<byte> signingInput,
        ReadOnlySpan<byte> signature)
    {
        if (!algorithm.MatchesEcdsaCurve(key.CurveOid, key.AsymmetricKeySize))
            return false;

        try
        {
            using var ecdsa = ECDsa.Create(key.EcPublicParameters!.Value);
            return ecdsa.VerifyData(
                signingInput,
                signature,
                algorithm.HashAlgorithm(),
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
