namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed record TiaChangeSet(
    IReadOnlyList<string> ModifiedFiles,
    IReadOnlyList<string> AddedFiles,
    IReadOnlyList<string> DeletedFiles,
    bool UsedGit,
    string? GitHead,
    bool FullInvalidation,
    string? FullInvalidationReason,
    IReadOnlyDictionary<string, TiaFileRecord> CurrentFiles)
{
    internal bool HasAnyChanges => ModifiedFiles.Count > 0 || AddedFiles.Count > 0 || DeletedFiles.Count > 0;

    internal IEnumerable<string> AllChangedPaths =>
        ModifiedFiles.Concat(AddedFiles).Concat(DeletedFiles);
}
