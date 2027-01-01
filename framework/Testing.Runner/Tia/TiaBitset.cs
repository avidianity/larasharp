using System.Buffers.Binary;
using System.Numerics;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaBitset
{
    internal static ulong[] SetBit(ulong[] words, int bitIndex)
    {
        if (bitIndex < 0)
            return words;

        var wordIndex = bitIndex >> 6;
        if (wordIndex >= words.Length)
        {
            var resized = new ulong[wordIndex + 1];
            Array.Copy(words, resized, words.Length);
            words = resized;
        }

        words[wordIndex] |= 1UL << (bitIndex & 63);
        return words;
    }

    internal static bool HasBit(ReadOnlySpan<ulong> words, int bitIndex)
    {
        if (bitIndex < 0)
            return false;

        var wordIndex = bitIndex >> 6;
        return wordIndex < words.Length && (words[wordIndex] & (1UL << (bitIndex & 63))) != 0;
    }

    internal static ulong[] Union(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right)
    {
        var maxLength = Math.Max(left.Length, right.Length);
        if (maxLength == 0)
            return [];

        var result = new ulong[maxLength];
        for (var i = 0; i < left.Length; i++)
            result[i] |= left[i];
        for (var i = 0; i < right.Length; i++)
            result[i] |= right[i];

        return TrimTrailingZeros(result);
    }

    internal static bool Intersects(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right)
    {
        var count = Math.Min(left.Length, right.Length);
        for (var i = 0; i < count; i++)
        {
            if ((left[i] & right[i]) != 0)
                return true;
        }

        return false;
    }

    internal static IReadOnlyList<int> EnumerateSetBits(ReadOnlySpan<ulong> words)
    {
        var result = new List<int>();
        for (var wordIndex = 0; wordIndex < words.Length; wordIndex++)
        {
            var word = words[wordIndex];
            while (word != 0)
            {
                var bit = BitOperations.TrailingZeroCount(word);
                result.Add((wordIndex << 6) + bit);
                word &= word - 1;
            }
        }

        return result;
    }

    internal static byte[] ToBytes(ReadOnlySpan<ulong> words)
    {
        var trimmedLength = FindTrimmedLength(words);
        if (trimmedLength == 0)
            return [];

        var bytes = new byte[trimmedLength * sizeof(ulong)];
        for (var i = 0; i < trimmedLength; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * sizeof(ulong), sizeof(ulong)), words[i]);

        return bytes;
    }

    internal static ulong[] FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0 || (bytes.Length & 7) != 0)
            return [];

        var words = new ulong[bytes.Length / sizeof(ulong)];
        for (var i = 0; i < words.Length; i++)
            words[i] = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i * sizeof(ulong), sizeof(ulong)));

        return TrimTrailingZeros(words);
    }

    private static ulong[] TrimTrailingZeros(ulong[] words)
    {
        var trimmed = FindTrimmedLength(words);
        if (trimmed == words.Length)
            return words;
        if (trimmed == 0)
            return [];

        var copy = new ulong[trimmed];
        Array.Copy(words, copy, trimmed);
        return copy;
    }

    private static int FindTrimmedLength(ReadOnlySpan<ulong> words)
    {
        var length = words.Length;
        while (length > 0 && words[length - 1] == 0)
            length--;
        return length;
    }
}
