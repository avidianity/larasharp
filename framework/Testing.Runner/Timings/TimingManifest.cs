namespace Larasharp.Framework.Testing.Runner.Timings;

internal sealed record TimingManifest(
    int Schema,
    IReadOnlyDictionary<string, ProjectTimingManifest> Projects)
{
    internal const int CurrentSchema = 1;
}
