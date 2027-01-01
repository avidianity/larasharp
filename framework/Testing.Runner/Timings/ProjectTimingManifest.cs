namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed record ProjectTimingManifest(
    IReadOnlyDictionary<string, ClassTimingEntry> Classes,
    IReadOnlyDictionary<string, CollectionOverheadEntry> CollectionOverheads);
