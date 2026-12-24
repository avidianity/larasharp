namespace Larasharp.Framework.Authentication;

/// <summary>Checks the JOSE header of a token before its signature is verified.</summary>
internal static class JwtHeader
{
    internal static bool TryValidate(
        JwtOptions options,
        byte[] headerBytes,
        out Dictionary<string, object?> header,
        out string? keyId,
        out string? failureReason)
    {
        keyId = null;
        if (!JwtJsonCodec.TryParseObject(headerBytes, out header))
        {
            failureReason = "malformed_header";
            return false;
        }

        if (header.ContainsKey("crit"))
        {
            failureReason = "unsupported_critical_header";
            return false;
        }

        var alg = JwtJsonCodec.GetString(header, "alg");
        if (string.IsNullOrEmpty(alg)
            || string.Equals(alg, "none", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(alg, options.Algorithm.ToHeaderName(), StringComparison.Ordinal))
        {
            failureReason = "invalid_algorithm";
            return false;
        }

        if (!MatchesType(options.HeaderType, header))
        {
            failureReason = "invalid_header_type";
            return false;
        }

        keyId = JwtJsonCodec.GetString(header, "kid");
        failureReason = null;
        return true;
    }

    private static bool MatchesType(string expected, Dictionary<string, object?> header)
    {
        const string mediaTypePrefix = "application/";
        if (!header.TryGetValue("typ", out var value))
            return string.Equals(expected, JwtOptions.DefaultHeaderType, StringComparison.OrdinalIgnoreCase);
        if (value is not string type)
            return false;
        if (type.StartsWith(mediaTypePrefix, StringComparison.OrdinalIgnoreCase))
            type = type[mediaTypePrefix.Length..];
        return string.Equals(type, expected, StringComparison.OrdinalIgnoreCase);
    }
}
