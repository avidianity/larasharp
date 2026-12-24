namespace Larasharp.Framework.Support;

internal static class UlidCodec
{
    internal const int Length = 26;
    internal const long MaxUnixMilliseconds = 0xFFFF_FFFF_FFFF;

    private static ReadOnlySpan<byte> LowerUtf8Alphabet => "0123456789abcdefghjkmnpqrstvwxyz"u8;
    private static ReadOnlySpan<byte> UpperUtf8Alphabet => "0123456789ABCDEFGHJKMNPQRSTVWXYZ"u8;

    private static ReadOnlySpan<sbyte> DecodeTable =>
    [
        -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1,
        -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1,
        -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, -1, -1, -1, -1, -1, -1,
        -1, 10, 11, 12, 13, 14, 15, 16, 17, -1, 18, 19, -1, 20, 21, -1,
        22, 23, 24, 25, 26, -1, 27, 28, 29, 30, 31, -1, -1, -1, -1, -1,
        -1, 10, 11, 12, 13, 14, 15, 16, 17, -1, 18, 19, -1, 20, 21, -1,
        22, 23, 24, 25, 26, -1, 27, 28, 29, 30, 31, -1, -1, -1, -1, -1,
    ];

    internal static bool ResolveUppercase(ReadOnlySpan<char> format) => format switch
    {
        "" or "L" => false,
        "U" => true,
        _ => throw new FormatException($"Format string '{format}' is not supported for Ulid."),
    };

    internal static bool TryParse(ReadOnlySpan<char> value, out Ulid result)
    {
        if (value.Length != Length || value[0] is < '0' or > '7')
        {
            result = default;
            return false;
        }

        Span<byte> digits = stackalloc byte[Length];
        var table = DecodeTable;
        for (var i = 0; i < Length; i++)
        {
            var ch = value[i];
            if (ch >= 128)
            {
                result = default;
                return false;
            }

            var decoded = table[ch];
            if (decoded < 0)
            {
                result = default;
                return false;
            }

            digits[i] = (byte)decoded;
        }

        result = FromDigits(digits);
        return true;
    }

    internal static string FormatString(ulong high, ulong low, bool uppercase) =>
        string.Create(Length, (high, low, uppercase), static (span, state) =>
            WriteChars(state.high, state.low, span, state.uppercase));

    internal static bool TryFormatChars(ulong high, ulong low, Span<char> destination, bool uppercase, out int charsWritten)
    {
        if (destination.Length < Length)
        {
            charsWritten = 0;
            return false;
        }

        WriteChars(high, low, destination, uppercase);
        charsWritten = Length;
        return true;
    }

    internal static bool TryFormatUtf8(ulong high, ulong low, Span<byte> destination, bool uppercase, out int bytesWritten)
    {
        if (destination.Length < Length)
        {
            bytesWritten = 0;
            return false;
        }

        WriteUtf8(high, low, destination, uppercase);
        bytesWritten = Length;
        return true;
    }

    private static Ulid FromDigits(ReadOnlySpan<byte> d)
    {
        ulong ts = 0;
        for (var i = 0; i < 10; i++)
            ts = (ts << 5) | d[i];

        var randHigh = ((ulong)d[10] << 11) | ((ulong)d[11] << 6) | ((ulong)d[12] << 1) | ((ulong)d[13] >> 4);
        var high = (ts << 16) | randHigh;

        ulong low = (ulong)(d[13] & 0x0F);
        for (var i = 14; i < Length; i++)
            low = (low << 5) | d[i];

        return new Ulid(high, low);
    }

    private static void WriteChars(ulong high, ulong low, Span<char> target, bool uppercase)
    {
        Span<byte> utf8 = stackalloc byte[Length];
        WriteUtf8(high, low, utf8, uppercase);
        for (var i = 0; i < Length; i++)
            target[i] = (char)utf8[i];
    }

    private static void WriteUtf8(ulong high, ulong low, Span<byte> target, bool uppercase)
    {
        var alphabet = uppercase ? UpperUtf8Alphabet : LowerUtf8Alphabet;
        var ts = high >> 16;
        for (var i = 9; i >= 0; i--)
        {
            target[i] = alphabet[(int)(ts & 31)];
            ts >>= 5;
        }

        var randHigh = high & 0xFFFF;
        target[10] = alphabet[(int)((randHigh >> 11) & 31)];
        target[11] = alphabet[(int)((randHigh >> 6) & 31)];
        target[12] = alphabet[(int)((randHigh >> 1) & 31)];
        target[13] = alphabet[(int)(((randHigh & 1) << 4) | (low >> 60))];

        var remaining = low;
        for (var i = 25; i >= 14; i--)
        {
            target[i] = alphabet[(int)(remaining & 31)];
            remaining >>= 5;
        }
    }
}
