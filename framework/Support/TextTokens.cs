using System.Security.Cryptography;
using System.Text.Json;

namespace Larasharp.Framework.Support;

internal static class TextTokens
{
    private const string AlphaNumeric = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const string LowerLetters = "abcdefghijklmnopqrstuvwxyz";
    private const string UpperLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Digits = "0123456789";
    private const string Symbols = "~!#$%^&*()-_.,<>?/\\{}[]|:;";
    private const string CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly string[] DefaultUrlProtocols = ["http", "https"];

    internal static bool IsUuid(string? value) =>
        value is { Length: 36 } && Guid.TryParseExact(value, "D", out _);

    internal static bool IsUlid(string? value)
    {
        if (value is null || value.Length != 26)
            return false;
        if (value[0] is < '0' or > '7')
            return false;
        foreach (var ch in value)
        {
            if (CrockfordAlphabet.IndexOf(char.ToUpperInvariant(ch), StringComparison.Ordinal) < 0)
                return false;
        }
        return true;
    }

    internal static bool IsJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            using var document = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool IsUrl(string? value, params string[] protocols)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;
        if (string.IsNullOrEmpty(uri.Host))
            return false;
        var allowed = protocols is { Length: > 0 } ? protocols : DefaultUrlProtocols;
        return allowed.Any(protocol => string.Equals(uri.Scheme, protocol, StringComparison.OrdinalIgnoreCase));
    }

    internal static string Random(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return length == 0 ? string.Empty : RandomNumberGenerator.GetString(AlphaNumeric, length);
    }

    internal static string Password(int length, bool letters, bool numbers, bool symbols, bool spaces)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);

        var groups = BuildPasswordGroups(letters, numbers, symbols, spaces);
        if (groups.Count == 0)
            throw new ArgumentException("At least one character group must be enabled.", nameof(letters));

        var combined = string.Concat(groups);
        var chars = new char[length];
        var filled = 0;

        foreach (var group in groups)
        {
            if (filled >= length)
                break;
            chars[filled++] = group[RandomNumberGenerator.GetInt32(group.Length)];
        }

        while (filled < length)
            chars[filled++] = combined[RandomNumberGenerator.GetInt32(combined.Length)];

        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    internal static string Ulid(DateTimeOffset? timestamp)
    {
        var unixMs = (timestamp ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        if (unixMs is < 0 or > 0xFFFF_FFFF_FFFF)
            throw new ArgumentOutOfRangeException(nameof(timestamp), timestamp, "Timestamp is out of ULID range.");

        Span<byte> random = stackalloc byte[10];
        RandomNumberGenerator.Fill(random);

        Span<char> chars = stackalloc char[26];
        for (var i = 9; i >= 0; i--)
        {
            chars[i] = CrockfordAlphabet[(int)(unixMs & 31)];
            unixMs >>= 5;
        }

        EncodeRandomBits(random, chars[10..]);
        return new string(chars);
    }

    private static List<string> BuildPasswordGroups(bool letters, bool numbers, bool symbols, bool spaces)
    {
        var groups = new List<string>(5);
        if (letters)
        {
            groups.Add(LowerLetters);
            groups.Add(UpperLetters);
        }
        if (numbers)
            groups.Add(Digits);
        if (symbols)
            groups.Add(Symbols);
        if (spaces)
            groups.Add(" ");
        return groups;
    }

    private static void EncodeRandomBits(ReadOnlySpan<byte> random, Span<char> target)
    {
        var buffer = 0;
        var bits = 0;
        var index = 0;
        foreach (var value in random)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                target[index++] = CrockfordAlphabet[(buffer >> bits) & 31];
            }
        }
    }
}
