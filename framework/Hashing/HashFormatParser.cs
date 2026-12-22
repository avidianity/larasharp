using System.Collections.ObjectModel;
using System.Globalization;

namespace Larasharp.Framework.Hashing;

internal static class HashFormatParser
{
    private const int BcryptLength = 60;
    private const int MinBcryptCost = 4;
    private const int MaxBcryptCost = 31;
    private const int MinPhcSaltChars = 11;
    private const int MinPhcHashChars = 6;

    internal static HashInfo Parse(string? hashedValue)
    {
        if (string.IsNullOrEmpty(hashedValue))
            return HashInfo.Unknown;

        if (TryParseBcrypt(hashedValue, out var bcryptInfo))
            return bcryptInfo;

        if (TryParseArgon2(hashedValue, out var argonInfo))
            return argonInfo;

        return HashInfo.Unknown;
    }

    internal static bool IsHashed(string? value) => Parse(value).IsKnown;

    private static bool TryParseBcrypt(string value, out HashInfo info)
    {
        info = HashInfo.Unknown;
        if (value.Length != BcryptLength || !HasBcryptPrefix(value) || value[6] != '$')
            return false;

        var costSpan = value.AsSpan(4, 2);
        if (!char.IsAsciiDigit(costSpan[0]) || !char.IsAsciiDigit(costSpan[1]))
            return false;

        var cost = ((costSpan[0] - '0') * 10) + (costSpan[1] - '0');
        if (cost is < MinBcryptCost or > MaxBcryptCost || !IsValidBcryptBody(value.AsSpan(7)))
            return false;

        var options = new ReadOnlyDictionary<string, int>(
            new Dictionary<string, int>(1, StringComparer.Ordinal) { ["cost"] = cost });
        info = new HashInfo("bcrypt", "bcrypt", options);
        return true;
    }

    private static bool HasBcryptPrefix(string value) =>
        value.StartsWith("$2a$", StringComparison.Ordinal)
        || value.StartsWith("$2b$", StringComparison.Ordinal)
        || value.StartsWith("$2y$", StringComparison.Ordinal);

    private static bool IsValidBcryptBody(ReadOnlySpan<char> body)
    {
        foreach (var character in body)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '/'))
                return false;
        }
        return true;
    }

    private static bool TryParseArgon2(string value, out HashInfo info)
    {
        info = HashInfo.Unknown;
        if (!value.StartsWith("$argon2id$", StringComparison.Ordinal)
            && !value.StartsWith("$argon2i$", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = value.Split('$');
        if (parts.Length != 6 || parts[0].Length != 0 || parts[2] is not ("v=19" or "v=16"))
            return false;

        if (!TryParseArgon2Parameters(parts[3], out var memory, out var time, out var threads))
            return false;

        if (!IsPhcBase64(parts[4], MinPhcSaltChars) || !IsPhcBase64(parts[5], MinPhcHashChars))
            return false;

        var algorithm = parts[1];
        var options = new ReadOnlyDictionary<string, int>(
            new Dictionary<string, int>(3, StringComparer.Ordinal)
            {
                ["memory_cost"] = memory,
                ["time_cost"] = time,
                ["threads"] = threads,
            });
        info = new HashInfo(algorithm, algorithm, options);
        return true;
    }

    private static bool TryParseArgon2Parameters(string segment, out int memory, out int time, out int threads)
    {
        memory = 0;
        time = 0;
        threads = 0;
        var pairs = segment.Split(',');
        return pairs.Length == 3
            && TryParsePrefixedPositiveInt(pairs[0], "m=", out memory)
            && TryParsePrefixedPositiveInt(pairs[1], "t=", out time)
            && TryParsePrefixedPositiveInt(pairs[2], "p=", out threads);
    }

    private static bool TryParsePrefixedPositiveInt(string token, string prefix, out int value)
    {
        value = 0;
        if (!token.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var numberSpan = token.AsSpan(prefix.Length);
        return numberSpan.Length > 0
            && int.TryParse(numberSpan, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value > 0;
    }

    private static bool IsPhcBase64(string segment, int minLength)
    {
        if (segment.Length < minLength || segment.Length % 4 == 1)
            return false;

        foreach (var character in segment)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('+' or '/'))
                return false;
        }
        return true;
    }
}
