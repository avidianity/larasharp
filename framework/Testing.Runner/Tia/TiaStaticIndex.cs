namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaStaticIndex
{
    internal static int SyncIncremental(
        string repoRoot,
        TiaStoreWriter writer,
        TiaStoreSnapshot priorSnapshot,
        IReadOnlySet<string>? changedCsPaths)
    {
        var currentCsFiles = writer.ListCSharpFiles();
        var (symbolsByFileId, removedCount) = PruneRemovedSymbols(writer, currentCsFiles, priorSnapshot.SymbolsByFileId);

        var reparsed = 0;
        foreach (var (fileId, relativePath) in currentCsFiles)
        {
            if (!NeedsReparse(fileId, relativePath, symbolsByFileId, changedCsPaths))
                continue;

            var analyzed = AnalyzeFile(repoRoot, relativePath);
            writer.UpsertStaticFileSymbols(fileId, analyzed);
            symbolsByFileId[fileId] = analyzed;
            reparsed++;
        }

        if (reparsed > 0 || removedCount > 0)
            writer.ReplaceAllStaticEdges(BuildEdges(symbolsByFileId));

        return reparsed;
    }

    private static (Dictionary<int, TiaStaticSymbols> Kept, int RemovedCount) PruneRemovedSymbols(
        TiaStoreWriter writer,
        Dictionary<int, string> currentCsFiles,
        IReadOnlyDictionary<int, TiaStaticSymbols> priorSymbols)
    {
        var kept = new Dictionary<int, TiaStaticSymbols>(currentCsFiles.Count);
        var removedIds = new List<int>();
        foreach (var (fileId, existingSymbols) in priorSymbols)
        {
            if (currentCsFiles.ContainsKey(fileId))
                kept[fileId] = existingSymbols;
            else
                removedIds.Add(fileId);
        }

        if (removedIds.Count > 0)
            writer.DeleteStaticFileSymbols(removedIds);

        return (kept, removedIds.Count);
    }

    private static bool NeedsReparse(
        int fileId,
        string relativePath,
        Dictionary<int, TiaStaticSymbols> symbolsByFileId,
        IReadOnlySet<string>? changedCsPaths) =>
        !symbolsByFileId.ContainsKey(fileId)
        || (changedCsPaths is not null && changedCsPaths.Contains(relativePath));

    private static TiaStaticSymbols AnalyzeFile(string repoRoot, string relativePath)
    {
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(fullPath)
            ? TiaStaticAnalyzer.AnalyzeSource(File.ReadAllText(fullPath))
            : TiaStaticSymbols.Empty;
    }

    private static List<(int SourceFileId, int ReferencingFileId)> BuildEdges(
        Dictionary<int, TiaStaticSymbols> symbolsByFileId)
    {
        var declarersBySymbol = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var (fileId, symbols) in symbolsByFileId)
        {
            foreach (var declared in symbols.DeclaredSymbols)
            {
                if (!declarersBySymbol.TryGetValue(declared, out var list))
                {
                    list = [];
                    declarersBySymbol[declared] = list;
                }

                list.Add(fileId);
            }
        }

        var edges = new HashSet<(int SourceFileId, int ReferencingFileId)>();
        foreach (var (refFileId, symbols) in symbolsByFileId)
            AddReferencingEdges(refFileId, symbols.ReferencedSymbols, declarersBySymbol, edges);

        return [.. edges];
    }

    private static void AddReferencingEdges(
        int refFileId,
        IReadOnlyList<string> referencedSymbols,
        Dictionary<string, List<int>> declarersBySymbol,
        HashSet<(int SourceFileId, int ReferencingFileId)> edges)
    {
        foreach (var symbol in referencedSymbols)
        {
            if (!declarersBySymbol.TryGetValue(symbol, out var declarers))
                continue;

            foreach (var sourceFileId in declarers)
            {
                if (sourceFileId != refFileId)
                    edges.Add((sourceFileId, refFileId));
            }
        }
    }
}
