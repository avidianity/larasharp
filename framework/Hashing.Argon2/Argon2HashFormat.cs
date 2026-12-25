using System.Collections.ObjectModel;
using System.Globalization;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Hashing;

/// <summary>Reads hashes in the PHC format <c>$argon2id$v=19$m=65536,t=4,p=1$salt$hash</c>.</summary>
internal static class Argon2HashFormat
{
    private const int MinSaltChars = 11;
    private const int MinHashChars = 6;

    /// <summary>
    /// Reads a hash that the given algorithm made, such as <c>argon2id</c>.
    /// A cost above the limits of <see cref="ArgonOptions"/> gives an unknown hash, so nothing runs it.
    /// </summary>
    internal static HashInfo Parse(string? value, string algorithm)
    {
        var parts = value?.Split('$') ?? [];
        if (parts.Length != 6 || parts[0].Length != 0 || parts[1] != algorithm || parts[2] is not ("v=19" or "v=16"))
            return HashInfo.Unknown;

        if (!TryParseParameters(parts[3], out var memory, out var time, out var threads))
            return HashInfo.Unknown;

        if (!IsPhcBase64(parts[4], MinSaltChars) || !IsPhcBase64(parts[5], MinHashChars))
            return HashInfo.Unknown;

        var options = new ReadOnlyDictionary<string, int>(
            new Dictionary<string, int>(3, StringComparer.Ordinal)
            {
                ["memory_cost"] = memory,
                ["time_cost"] = time,
                ["threads"] = threads,
            });
        return new HashInfo(algorithm, algorithm, options);
    }

    private static bool TryParseParameters(string segment, out int memory, out int time, out int threads)
    {
        memory = 0;
        time = 0;
        threads = 0;
        var pairs = segment.Split(',');
        return pairs.Length == 3
            && TryParseCost(pairs[0], "m=", ArgonOptions.MaxMemory, out memory)
            && TryParseCost(pairs[1], "t=", ArgonOptions.MaxTime, out time)
            && TryParseCost(pairs[2], "p=", ArgonOptions.MaxThreads, out threads);
    }

    private static bool TryParseCost(string token, string prefix, int maximum, out int value)
    {
        value = 0;
        if (!token.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var numberSpan = token.AsSpan(prefix.Length);
        return numberSpan.Length > 0
            && int.TryParse(numberSpan, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value > 0
            && value <= maximum;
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
