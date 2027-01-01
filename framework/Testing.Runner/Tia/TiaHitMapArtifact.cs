using System.Text;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaHitMapArtifact
{
    private const uint Magic = 0x4149544C; // "LTIA"
    private const int FormatVersion = 2;

    internal static string WriteAtomic(string tiaDirectory, TiaHitMapRecord record)
    {
        Directory.CreateDirectory(tiaDirectory);
        var destination = Path.Combine(tiaDirectory, $"run-{Environment.ProcessId}-{Guid.NewGuid():N}.bin");
        var tempPath = destination + ".tmp";

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false))
                WritePayload(writer, record);

            File.Move(tempPath, destination, overwrite: true);
            return destination;
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    internal static TiaHitMapRecord Read(string artifactPath)
    {
        using var stream = new FileStream(artifactPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
        var magic = reader.ReadUInt32();
        var version = reader.ReadInt32();
        if (magic != Magic || version != FormatVersion)
            throw new InvalidDataException($"Unsupported TIA hit-map artifact '{artifactPath}'.");

        var assemblyName = reader.ReadString();
        var files = ReadFileTable(reader);
        var globalBits = ReadBitset(reader);
        var cctor = ReadCctorClosure(reader);
        var tests = ReadTests(reader);
        return new TiaHitMapRecord(files, globalBits, cctor, tests, assemblyName);
    }

    internal static int IngestPending(
        string repoRoot,
        TiaStore store,
        string? gitHead,
        string environmentFingerprint,
        IReadOnlySet<string>? liveDiscoveredTestIds = null,
        string? assemblyName = null,
        IReadOnlyCollection<string>? deletedFilePaths = null,
        IReadOnlyDictionary<string, TiaFileRecord>? baselineFilesToSync = null,
        IReadOnlySet<string>? changedCsPaths = null)
    {
        var artifacts = Directory.Exists(store.DirectoryPath)
            ? Directory.EnumerateFiles(store.DirectoryPath, "run-*.bin")
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray()
            : [];

        var hasMaintenanceWork = store.Exists
            && (liveDiscoveredTestIds is not null || (deletedFilePaths is { Count: > 0 }) || (baselineFilesToSync is { Count: > 0 }));
        if (artifacts.Length == 0 && !hasMaintenanceWork)
            return 0;

        var existingSnapshot = store.LoadSnapshot();
        var ingested = new List<string>(artifacts.Length);
        store.Commit(writer =>
        {
            if (!string.IsNullOrWhiteSpace(gitHead))
                writer.SetMetadata("git_head", gitHead);
            writer.SetMetadata("env_fingerprint", environmentFingerprint);

            if (baselineFilesToSync is not null)
            {
                foreach (var file in baselineFilesToSync.Values)
                    writer.UpsertFile(file.Path, file.Sha256, file.Length, file.LastWriteUtcTicks);
            }

            foreach (var path in artifacts)
            {
                ApplyArtifact(repoRoot, writer, existingSnapshot, Read(path));
                ingested.Add(path);
            }

            if (deletedFilePaths is not null)
            {
                foreach (var deletedPath in deletedFilePaths)
                    writer.DeleteFile(deletedPath);
            }

            if (liveDiscoveredTestIds is not null)
                PruneDeletedTests(writer, existingSnapshot, liveDiscoveredTestIds, assemblyName);

            _ = TiaStaticIndex.SyncIncremental(repoRoot, writer, existingSnapshot, changedCsPaths);
        });

        foreach (var path in ingested)
        {
            if (File.Exists(path))
                File.Delete(path);
        }

        return ingested.Count;
    }

    private static void ApplyArtifact(
        string repoRoot,
        TiaStoreWriter writer,
        TiaStoreSnapshot priorSnapshot,
        TiaHitMapRecord record)
    {
        var localToDbFileId = UpsertArtifactFiles(repoRoot, writer, priorSnapshot, record.FileTable);

        foreach (var (declaringLocal, targetsLocal) in record.CctorClosure)
        {
            if (!localToDbFileId.TryGetValue(declaringLocal, out var declaringDb))
                continue;

            var targetDbs = targetsLocal
                .Where(localToDbFileId.ContainsKey)
                .Select(local => localToDbFileId[local]);
            writer.ReplaceCctorEdges(declaringDb, targetDbs);
        }

        foreach (var test in record.Tests)
        {
            var mappedBits = RemapBitset(TiaBitset.Union(test.TouchedFileBits, record.GlobalUnattributedBits), localToDbFileId);
            if (test.Outcome == TiaTestOutcome.Failed && priorSnapshot.TestsByUniqueId.TryGetValue(test.UniqueId, out var prior))
                mappedBits = TiaBitset.Union(mappedBits, prior.TouchedFiles);

            writer.UpsertTest(
                test.UniqueId,
                test.DisplayName,
                test.ClassName,
                test.Outcome,
                mappedBits,
                test.AlwaysRun,
                record.AssemblyName);
        }
    }

    private static Dictionary<int, int> UpsertArtifactFiles(
        string repoRoot,
        TiaStoreWriter writer,
        TiaStoreSnapshot priorSnapshot,
        IReadOnlyDictionary<int, string> fileTable)
    {
        var localToDb = new Dictionary<int, int>(fileTable.Count);
        foreach (var (localId, relPath) in fileTable)
        {
            var fullPath = Path.Combine(repoRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
            var info = new FileInfo(fullPath);
            if (!info.Exists)
                continue;

            string sha256;
            if (priorSnapshot.FilesByPath.TryGetValue(relPath, out var cached)
                && cached.Length == info.Length
                && cached.LastWriteUtcTicks == info.LastWriteTimeUtc.Ticks)
            {
                sha256 = cached.Sha256;
            }
            else
            {
                sha256 = TiaChangeDetector.ComputeSha256(fullPath);
            }

            localToDb[localId] = writer.UpsertFile(relPath, sha256, info.Length, info.LastWriteTimeUtc.Ticks);
        }

        return localToDb;
    }

    private static ulong[] RemapBitset(ulong[] localBits, Dictionary<int, int> localToDb)
    {
        ulong[] result = [];
        foreach (var localId in TiaBitset.EnumerateSetBits(localBits))
        {
            if (localToDb.TryGetValue(localId, out var dbId))
                result = TiaBitset.SetBit(result, dbId);
        }

        return result;
    }

    private static void PruneDeletedTests(
        TiaStoreWriter writer,
        TiaStoreSnapshot priorSnapshot,
        IReadOnlySet<string> liveDiscoveredTestIds,
        string? assemblyName)
    {
        var deleted = priorSnapshot.TestsByUniqueId.Values
            .Where(record => MatchesAssemblyScope(record.AssemblyName, assemblyName)
                && !liveDiscoveredTestIds.Contains(record.UniqueId))
            .Select(static record => record.UniqueId)
            .ToArray();
        if (deleted.Length > 0)
            writer.DeleteTests(deleted);
    }

    private static bool MatchesAssemblyScope(string recordAssembly, string? currentAssembly) =>
        string.IsNullOrEmpty(currentAssembly)
        || string.IsNullOrEmpty(recordAssembly)
        || string.Equals(recordAssembly, currentAssembly, StringComparison.Ordinal);

    private static void WritePayload(BinaryWriter writer, TiaHitMapRecord record)
    {
        writer.Write(Magic);
        writer.Write(FormatVersion);
        writer.Write(record.AssemblyName ?? string.Empty);

        writer.Write(record.FileTable.Count);
        foreach (var (id, path) in record.FileTable)
        {
            writer.Write(id);
            writer.Write(path);
        }

        WriteBitset(writer, record.GlobalUnattributedBits);

        writer.Write(record.CctorClosure.Count);
        foreach (var (declaring, targets) in record.CctorClosure)
        {
            writer.Write(declaring);
            writer.Write(targets.Count);
            foreach (var target in targets)
                writer.Write(target);
        }

        writer.Write(record.Tests.Count);
        foreach (var test in record.Tests)
        {
            writer.Write(test.UniqueId);
            writer.Write(test.DisplayName);
            writer.Write(test.ClassName);
            writer.Write((byte)test.Outcome);
            writer.Write(test.AlwaysRun);
            WriteBitset(writer, test.TouchedFileBits);
        }
    }

    private static Dictionary<int, string> ReadFileTable(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        var result = new Dictionary<int, string>(count);
        for (var i = 0; i < count; i++)
            result[reader.ReadInt32()] = reader.ReadString();
        return result;
    }

    private static Dictionary<int, IReadOnlyList<int>> ReadCctorClosure(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        var result = new Dictionary<int, IReadOnlyList<int>>(count);
        for (var i = 0; i < count; i++)
        {
            var declaring = reader.ReadInt32();
            var targetCount = reader.ReadInt32();
            var targets = new int[targetCount];
            for (var j = 0; j < targetCount; j++)
                targets[j] = reader.ReadInt32();
            result[declaring] = targets;
        }

        return result;
    }

    private static List<TiaRecordedTest> ReadTests(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        var result = new List<TiaRecordedTest>(count);
        for (var i = 0; i < count; i++)
        {
            var uniqueId = reader.ReadString();
            var displayName = reader.ReadString();
            var className = reader.ReadString();
            var outcome = (TiaTestOutcome)reader.ReadByte();
            var alwaysRun = reader.ReadBoolean();
            var bits = ReadBitset(reader);
            result.Add(new TiaRecordedTest(uniqueId, displayName, className, outcome, alwaysRun, bits));
        }

        return result;
    }

    private static void WriteBitset(BinaryWriter writer, ulong[] words)
    {
        var bytes = TiaBitset.ToBytes(words);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static ulong[] ReadBitset(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        return length <= 0 ? [] : TiaBitset.FromBytes(reader.ReadBytes(length));
    }
}
