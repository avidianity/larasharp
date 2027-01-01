using System.Collections.Concurrent;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal sealed class TiaRuntime : IDisposable
{
    private static readonly AsyncLocal<TiaScope?> ExplicitScopeSlot = new();
    private static volatile TiaRuntime? ActiveRuntime;

    [ThreadStatic]
    private static List<int>? CctorStack;

    private readonly ConcurrentDictionary<string, TiaScope> testScopes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TiaScope> classFixtureScopes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TiaScope> collectionFixtureScopes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(int Declaring, int Target), byte> cctorEdges = new();
    private readonly ConcurrentDictionary<long, TiaScope> scopeBySlot = new();
    private readonly ConcurrentDictionary<TiaScope, long> slotByScope = new();
    private readonly ConcurrentDictionary<string, string?> resolvedPathCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly TiaScope globalUnattributed = new();
    private readonly Lock fileTableSync = new();
    private TiaHttpAttributionBridge? httpBridge;
    private IDisposable? assetReadSubscription;
    private long nextSlotId;

    internal TiaRuntime(string repoRoot, string? outputDirectory = null)
    {
        RepoRoot = TiaFileTable.CanonicalizePath(repoRoot);
        OutputDirectory = string.IsNullOrWhiteSpace(outputDirectory) ? null : TiaFileTable.CanonicalizePath(outputDirectory);
        FileTable = TiaFileTable.LoadForRepository(RepoRoot, OutputDirectory);
    }

    internal static bool IsActive => ActiveRuntime is not null;

    internal static TiaRuntime? Current => ActiveRuntime;

    internal string RepoRoot { get; }

    internal string? OutputDirectory { get; }

    internal TiaFileTable FileTable { get; }

    internal static TiaRuntime BeginSession(string repoRoot, string? outputDirectory = null)
    {
        var runtime = new TiaRuntime(repoRoot, outputDirectory);
        ActiveRuntime = runtime;
        runtime.httpBridge = new TiaHttpAttributionBridge();
        runtime.assetReadSubscription = AssetReadObserver.Subscribe(RecordFilePath);
        return runtime;
    }

    internal long? TryGetCurrentScopeSlot()
    {
        var scope = ResolveActiveScope();
        if (ReferenceEquals(scope, globalUnattributed))
            return null;

        return slotByScope.GetOrAdd(scope, s =>
        {
            var slot = Interlocked.Increment(ref nextSlotId);
            scopeBySlot[slot] = s;
            return slot;
        });
    }

    internal TiaScope? TryGetScopeBySlot(long slotId) =>
        scopeBySlot.GetValueOrDefault(slotId);

    internal static IDisposable PushExplicitScope(TiaScope? scope) =>
        new ScopeRestore(SwapExplicitScope(scope));

    internal static TiaScope? SwapExplicitScope(TiaScope? scope)
    {
        var prior = ExplicitScopeSlot.Value;
        ExplicitScopeSlot.Value = scope;
        return prior;
    }

    internal TiaScope GetOrCreateTestScope(string testUniqueId) =>
        testScopes.GetOrAdd(testUniqueId, static _ => new TiaScope());

    internal TiaScope GetOrCreateClassFixtureScope(string classUniqueId) =>
        classFixtureScopes.GetOrAdd(classUniqueId, static _ => new TiaScope());

    internal TiaScope GetOrCreateCollectionFixtureScope(string collectionUniqueId) =>
        collectionFixtureScopes.GetOrAdd(collectionUniqueId, static _ => new TiaScope());

    internal static void RecordHit(int fileId)
    {
        var runtime = ActiveRuntime;
        if (runtime is null || fileId < 0)
            return;

        var scope = runtime.ResolveActiveScope();
        scope.RecordHit(fileId);

        var stack = CctorStack;
        if (stack is { Count: > 0 })
        {
            for (var i = 0; i < stack.Count; i++)
            {
                var declaring = stack[i];
                if (declaring != fileId)
                    runtime.cctorEdges.TryAdd((declaring, fileId), 0);
            }
        }
    }

    internal static void EnterCctor(int declaringFileId)
    {
        if (declaringFileId < 0)
            return;

        RecordHit(declaringFileId);
        CctorStack ??= new List<int>(4);
        CctorStack.Add(declaringFileId);
    }

    internal static void LeaveCctor()
    {
        var stack = CctorStack;
        if (stack is { Count: > 0 })
            stack.RemoveAt(stack.Count - 1);
    }

    internal int GetOrAssignFileId(string repoRelativePath)
    {
        lock (fileTableSync)
            return FileTable.GetOrAssign(repoRelativePath);
    }

    internal static void RecordFilePath(string path)
    {
        var runtime = ActiveRuntime;
        if (runtime is null)
            return;

        var repoRelative = runtime.TryMapToRepoRelative(path);
        if (repoRelative is null)
            return;

        RecordHit(runtime.GetOrAssignFileId(repoRelative));
    }

    internal string? TryMapToRepoRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        return resolvedPathCache.GetOrAdd(path, ResolveRepoRelativeUncached);
    }

    private string? ResolveRepoRelativeUncached(string path)
    {
        var fullPath = TiaFileTable.CanonicalizePath(path);
        if (OutputDirectory is not null)
        {
            var outWithSep = TiaFileTable.EnsureTrailingSeparator(OutputDirectory);
            if (fullPath.StartsWith(outWithSep, StringComparison.OrdinalIgnoreCase))
                return ResolveCopiedOutputPath(Path.GetRelativePath(OutputDirectory, fullPath));
        }

        var repoWithSep = TiaFileTable.EnsureTrailingSeparator(RepoRoot);
        if (fullPath.StartsWith(repoWithSep, StringComparison.OrdinalIgnoreCase))
            return TiaFileTable.Normalize(Path.GetRelativePath(RepoRoot, fullPath));

        return null;
    }

    private string? ResolveCopiedOutputPath(string relativeFromOutput)
    {
        var direct = Path.Combine(RepoRoot, relativeFromOutput);
        if (File.Exists(direct))
            return TiaFileTable.Normalize(relativeFromOutput);

        if (!Directory.Exists(RepoRoot))
            return null;

        foreach (var childDir in Directory.EnumerateDirectories(RepoRoot))
        {
            var name = Path.GetFileName(childDir);
            if (name.StartsWith('.', StringComparison.Ordinal) || name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                continue;

            var nested = Path.Combine(childDir, relativeFromOutput);
            if (File.Exists(nested))
                return TiaFileTable.Normalize(Path.GetRelativePath(RepoRoot, nested));
        }

        return null;
    }

    internal ulong[] SnapshotGlobalUnattributed() => globalUnattributed.Snapshot();

    internal ulong[] SnapshotCombinedTestBits(string testUniqueId, string? classUniqueId, string? collectionUniqueId)
    {
        ulong[] combined = testScopes.TryGetValue(testUniqueId, out var testScope)
            ? testScope.Snapshot()
            : [];

        if (!string.IsNullOrEmpty(classUniqueId) && classFixtureScopes.TryGetValue(classUniqueId, out var classScope))
            combined = TiaBitset.Union(combined, classScope.Snapshot());

        if (!string.IsNullOrEmpty(collectionUniqueId) && collectionFixtureScopes.TryGetValue(collectionUniqueId, out var collScope))
            combined = TiaBitset.Union(combined, collScope.Snapshot());

        return TiaBitset.Union(combined, globalUnattributed.Snapshot());
    }

    internal Dictionary<int, IReadOnlyList<int>> SnapshotCctorClosure()
    {
        var direct = new Dictionary<int, HashSet<int>>();
        foreach (var (declaring, target) in cctorEdges.Keys)
        {
            if (!direct.TryGetValue(declaring, out var set))
            {
                set = [];
                direct[declaring] = set;
            }

            set.Add(target);
        }

        var closure = new Dictionary<int, IReadOnlyList<int>>(direct.Count);
        foreach (var root in direct.Keys)
            closure[root] = ComputeReachable(root, direct);

        return closure;
    }

    internal IReadOnlyDictionary<int, string> SnapshotFileTable()
    {
        lock (fileTableSync)
            return new Dictionary<int, string>(FileTable.IdToPath);
    }

    public void Dispose()
    {
        assetReadSubscription?.Dispose();
        assetReadSubscription = null;

        httpBridge?.Dispose();
        httpBridge = null;

        if (ReferenceEquals(ActiveRuntime, this))
            ActiveRuntime = null;

        globalUnattributed.Dispose();
        foreach (var scope in testScopes.Values)
            scope.Dispose();
        foreach (var scope in classFixtureScopes.Values)
            scope.Dispose();
        foreach (var scope in collectionFixtureScopes.Values)
            scope.Dispose();
    }

    private TiaScope ResolveActiveScope()
    {
        if (ExplicitScopeSlot.Value is { } explicitScope)
            return explicitScope;

        var testContext = TestContext.Current;
        if (testContext is null)
            return globalUnattributed;

        if (testContext.TestCase is { } testCase)
            return GetOrCreateTestScope(testCase.UniqueID);

        if (testContext.TestClass is { } testClass)
            return GetOrCreateClassFixtureScope(testClass.UniqueID);

        if (testContext.TestCollection is { } testCollection)
            return GetOrCreateCollectionFixtureScope(testCollection.UniqueID);

        return globalUnattributed;
    }

    private static int[] ComputeReachable(int root, Dictionary<int, HashSet<int>> adjacency)
    {
        var visited = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!adjacency.TryGetValue(current, out var targets))
                continue;

            foreach (var next in targets)
            {
                if (next != root && visited.Add(next))
                    queue.Enqueue(next);
            }
        }

        var sorted = visited.ToArray();
        Array.Sort(sorted);
        return sorted;
    }

    private sealed class ScopeRestore(TiaScope? previous) : IDisposable
    {
        public void Dispose() => ExplicitScopeSlot.Value = previous;
    }
}
