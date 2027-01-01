namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed record CollectionOverheadObservation(
    string CollectionName,
    long OverheadMs,
    int ClassCount,
    bool Failed);
