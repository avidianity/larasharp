using System.Buffers;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaScope : IDisposable
{
    private const int InitialWords = 64;
    private readonly Lock sync = new();
    private ulong[] words;
    private int disposed;

    internal TiaScope(int initialWords = InitialWords)
    {
        var size = Math.Max(InitialWords, initialWords);
        words = ArrayPool<ulong>.Shared.Rent(size);
        Array.Clear(words, 0, words.Length);
    }

    internal void RecordHit(int fileId)
    {
        if (fileId < 0 || Volatile.Read(ref disposed) != 0)
            return;

        var wordIndex = fileId >> 6;
        var mask = 1UL << (fileId & 63);
        var current = Volatile.Read(ref words);
        if ((uint)wordIndex < (uint)current.Length && (Volatile.Read(ref current[wordIndex]) & mask) != 0)
            return;

        RecordHitSlow(wordIndex, mask);
    }

    internal ulong[] Snapshot()
    {
        lock (sync)
        {
            if (disposed != 0)
                return [];

            return TiaBitset.Union(words, []);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        lock (sync)
        {
            var rented = words;
            words = [];
            if (rented.Length > 0)
                ArrayPool<ulong>.Shared.Return(rented, clearArray: false);
        }
    }

    private void RecordHitSlow(int wordIndex, ulong mask)
    {
        lock (sync)
        {
            if (disposed != 0)
                return;

            if (wordIndex >= words.Length)
                GrowLocked(wordIndex + 1);

            words[wordIndex] |= mask;
        }
    }

    private void GrowLocked(int requiredWords)
    {
        var nextLength = Math.Max(requiredWords, words.Length * 2);
        var grown = ArrayPool<ulong>.Shared.Rent(nextLength);
        Array.Copy(words, grown, words.Length);
        Array.Clear(grown, words.Length, grown.Length - words.Length);
        var previous = words;
        Volatile.Write(ref words, grown);
        ArrayPool<ulong>.Shared.Return(previous, clearArray: false);
    }
}
