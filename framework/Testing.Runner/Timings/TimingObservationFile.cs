namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed record TimingObservationFile(
    int Schema,
    string Project,
    string? Shard,
    int? ShardIndex,
    int? ShardCount,
    bool CompleteSelection,
    IReadOnlyList<ClassTimingObservation> Classes,
    IReadOnlyList<CollectionOverheadObservation> CollectionOverheads)
{
    internal const int CurrentSchema = 1;
}
