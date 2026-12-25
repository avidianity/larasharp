using System.Collections.ObjectModel;

namespace Larasharp.Framework.Hashing;

/// <summary>Reads hashes in the format <c>$2y$cost$salt-and-hash</c>.</summary>
internal static class BcryptHashFormat
{
    private const int Length = 60;
    private const int MinCost = 4;
    private const int MaxCost = 31;

    internal static HashInfo Parse(string? value)
    {
        if (value is null || value.Length != Length || !HasPrefix(value) || value[6] != '$')
            return HashInfo.Unknown;

        var costSpan = value.AsSpan(4, 2);
        if (!char.IsAsciiDigit(costSpan[0]) || !char.IsAsciiDigit(costSpan[1]))
            return HashInfo.Unknown;

        var cost = ((costSpan[0] - '0') * 10) + (costSpan[1] - '0');
        if (cost is < MinCost or > MaxCost || !IsValidBody(value.AsSpan(7)))
            return HashInfo.Unknown;

        var options = new ReadOnlyDictionary<string, int>(
            new Dictionary<string, int>(1, StringComparer.Ordinal) { ["cost"] = cost });
        return new HashInfo("bcrypt", "bcrypt", options);
    }

    private static bool HasPrefix(string value) =>
        value.StartsWith("$2a$", StringComparison.Ordinal)
        || value.StartsWith("$2b$", StringComparison.Ordinal)
        || value.StartsWith("$2y$", StringComparison.Ordinal);

    private static bool IsValidBody(ReadOnlySpan<char> body)
    {
        foreach (var character in body)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '/'))
                return false;
        }
        return true;
    }
}
