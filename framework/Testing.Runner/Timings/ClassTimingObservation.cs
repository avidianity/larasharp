namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed record ClassTimingObservation(
    string ClassName,
    string? CollectionName,
    int ExecutedTests,
    int DiscoveredTests,
    long DurationMs,
    bool Failed,
    bool Partial);
