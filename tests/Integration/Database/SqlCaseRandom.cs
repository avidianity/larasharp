namespace Larasharp.Tests.Integration.Database;

/// <summary>A SplitMix64 generator, so that a seed gives the same cases on every .NET version.</summary>
internal sealed class SqlCaseRandom(ulong seed)
{
    private ulong state = seed;

    internal int Next(int maximum) => (int)NextInt64(maximum);

    internal int Next(int minimum, int maximum) => minimum + (int)NextInt64(maximum - minimum);

    internal long NextInt64(long maximum)
    {
        state += 0x9E3779B97F4A7C15;
        var mixed = (state ^ (state >> 30)) * 0xBF58476D1CE4E5B9;
        mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EB;
        return (long)((mixed ^ (mixed >> 31)) % (ulong)maximum);
    }
}
