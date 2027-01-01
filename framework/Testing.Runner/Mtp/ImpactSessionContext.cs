using Larasharp.Framework.Testing.Runner.Cli;

namespace Larasharp.Framework.Testing.Runner.Mtp;

internal sealed class ImpactSessionContext(RunnerOptions options)
{
    private static readonly Lock Gate = new();
    private static ImpactSessionContext? current;
    private readonly List<string> summaryLines = [];
    private readonly List<string> artifactPaths = [];

    internal static ImpactSessionContext? Current
    {
        get
        {
            lock (Gate)
                return current;
        }
    }

    internal RunnerOptions Options { get; } = options;

    internal static void SetCurrent(ImpactSessionContext? context)
    {
        lock (Gate)
            current = context;
    }

    internal void AddSummary(string line)
    {
        lock (summaryLines)
            summaryLines.Add(line);
    }

    internal string[] SnapshotSummary()
    {
        lock (summaryLines)
            return [.. summaryLines];
    }

    internal void AddArtifact(string filePath)
    {
        lock (artifactPaths)
            artifactPaths.Add(filePath);
    }

    internal string[] SnapshotArtifacts()
    {
        lock (artifactPaths)
            return [.. artifactPaths];
    }
}
