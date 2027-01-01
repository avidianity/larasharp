namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed record ClassTimingEntry(
    double EmaMs,
    int Samples,
    int Tests,
    long LastDurationMs);
