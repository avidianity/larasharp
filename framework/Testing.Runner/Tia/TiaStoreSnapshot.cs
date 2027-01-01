namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaStoreSnapshot(
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyDictionary<string, TiaFileRecord> FilesByPath,
    IReadOnlyDictionary<int, TiaFileRecord> FilesById,
    IReadOnlyDictionary<string, TiaTestRecord> TestsByUniqueId,
    IReadOnlyDictionary<int, ulong[]> FileDependents,
    IReadOnlyDictionary<int, IReadOnlyList<int>> CctorEdges,
    IReadOnlyDictionary<int, IReadOnlyList<int>> StaticEdges)
{
    internal static TiaStoreSnapshot Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, TiaFileRecord>(StringComparer.Ordinal),
        new Dictionary<int, TiaFileRecord>(),
        new Dictionary<string, TiaTestRecord>(StringComparer.Ordinal),
        new Dictionary<int, ulong[]>(),
        new Dictionary<int, IReadOnlyList<int>>(),
        new Dictionary<int, IReadOnlyList<int>>());

    internal string? GitHead => Metadata.GetValueOrDefault("git_head");

    internal string? EnvironmentFingerprint => Metadata.GetValueOrDefault("env_fingerprint");
}
