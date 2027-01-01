using System.Diagnostics;
using System.Security.Cryptography;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaChangeDetector
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".larasharp",
        ".vs",
        ".idea",
        "bin",
        "obj",
        "node_modules",
        "TestResults",
    };

    internal static TiaChangeSet Detect(
        string repoRoot,
        TiaStoreSnapshot baseline,
        string currentEnvironmentFingerprint,
        string? explicitGitBase = null)
    {
        var fullRoot = Path.GetFullPath(repoRoot);
        var gitInfo = TryReadGitCandidates(fullRoot, baseline.GitHead, explicitGitBase);
        var candidatePaths = gitInfo.UsedGit
            ? gitInfo.Candidates!.Concat(baseline.FilesByPath.Keys)
            : EnumerateWorkspacePaths(fullRoot, baseline.FilesByPath.Keys);

        return EvaluateCandidates(
            fullRoot,
            baseline,
            candidatePaths,
            gitInfo.UsedGit,
            gitInfo.Head,
            currentEnvironmentFingerprint);
    }

    internal static string ComputeSha256(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }

    private static TiaChangeSet EvaluateCandidates(
        string repoRoot,
        TiaStoreSnapshot baseline,
        IEnumerable<string> candidatePaths,
        bool usedGit,
        string? gitHead,
        string currentEnvironmentFingerprint)
    {
        var modified = new List<string>();
        var added = new List<string>();
        var deleted = new List<string>();
        var currentFiles = new Dictionary<string, TiaFileRecord>(baseline.FilesByPath, StringComparer.Ordinal);

        foreach (var path in candidatePaths.Distinct(StringComparer.Ordinal).OrderBy(static p => p, StringComparer.Ordinal))
        {
            if (IsIgnoredPath(path))
                continue;

            EvaluateSinglePath(repoRoot, path, baseline.FilesByPath, currentFiles, modified, added, deleted);
        }

        var (fullInvalidation, reason) = TiaFullInvalidationClassifier.Classify(
            modified.Concat(added).Concat(deleted),
            baseline.EnvironmentFingerprint,
            currentEnvironmentFingerprint);

        if (!fullInvalidation && baseline.FilesByPath.Count > 0 && added.Count > 0)
            (fullInvalidation, reason) = TiaNewFileClassifier.ClassifyAddedFiles(repoRoot, added);

        return new TiaChangeSet(modified, added, deleted, usedGit, gitHead, fullInvalidation, reason, currentFiles);
    }

    private static void EvaluateSinglePath(
        string repoRoot,
        string relativePath,
        IReadOnlyDictionary<string, TiaFileRecord> baselineFiles,
        Dictionary<string, TiaFileRecord> currentFiles,
        List<string> modified,
        List<string> added,
        List<string> deleted)
    {
        var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var hasBaseline = baselineFiles.TryGetValue(relativePath, out var prior);
        var info = new FileInfo(fullPath);

        if (!info.Exists)
        {
            if (hasBaseline)
            {
                deleted.Add(relativePath);
                currentFiles.Remove(relativePath);
            }

            return;
        }

        if (hasBaseline && info.Length == prior!.Length && info.LastWriteTimeUtc.Ticks == prior.LastWriteUtcTicks)
            return;

        var sha256 = ComputeSha256(fullPath);
        var updated = new TiaFileRecord(prior?.Id ?? 0, relativePath, sha256, info.Length, info.LastWriteTimeUtc.Ticks);
        currentFiles[relativePath] = updated;

        if (!hasBaseline)
            added.Add(relativePath);
        else if (!string.Equals(sha256, prior!.Sha256, StringComparison.Ordinal))
            modified.Add(relativePath);
    }

    private static (bool UsedGit, string? Head, HashSet<string>? Candidates) TryReadGitCandidates(
        string repoRoot,
        string? baselineHead,
        string? explicitGitBase)
    {
        if (!TryRunGit(repoRoot, out var prefix, "rev-parse", "--show-prefix")
            || prefix.Trim().Length != 0)
        {
            return (false, null, null);
        }

        var head = TryRunGit(repoRoot, out var headOut, "rev-parse", "HEAD") ? headOut.Trim() : null;
        var candidates = new HashSet<string>(StringComparer.Ordinal);

        CollectGitDiff(repoRoot, explicitGitBase, baselineHead, head, candidates);
        CollectGitStatus(repoRoot, candidates);
        return (true, head, candidates);
    }

    private static void CollectGitDiff(
        string repoRoot,
        string? explicitGitBase,
        string? baselineHead,
        string? currentHead,
        HashSet<string> candidates)
    {
        if (!string.IsNullOrWhiteSpace(explicitGitBase))
        {
            if (TryRunGit(repoRoot, out var output, "diff", "--name-only", "--no-renames", "-z", explicitGitBase))
                AddNullSeparatedPaths(output, candidates);
            return;
        }

        if (!string.IsNullOrWhiteSpace(baselineHead)
            && !string.IsNullOrWhiteSpace(currentHead)
            && !string.Equals(baselineHead, currentHead, StringComparison.Ordinal)
            && TryRunGit(repoRoot, out var commitDiff, "diff", "--name-only", "--no-renames", "-z", baselineHead, currentHead))
        {
            AddNullSeparatedPaths(commitDiff, candidates);
        }
    }

    private static void CollectGitStatus(string repoRoot, HashSet<string> candidates)
    {
        if (!TryRunGit(repoRoot, out var statusOut, "status", "--porcelain=v1", "-z", "--untracked-files=all", "--no-renames"))
            return;

        foreach (var entry in statusOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Length > 3)
                candidates.Add(entry[3..].Replace('\\', '/'));
        }
    }

    private static void AddNullSeparatedPaths(string output, HashSet<string> candidates)
    {
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(entry.Replace('\\', '/'));
    }

    private static HashSet<string> EnumerateWorkspacePaths(string repoRoot, IEnumerable<string> baselinePaths)
    {
        var paths = new HashSet<string>(baselinePaths, StringComparer.Ordinal);
        WalkDirectory(repoRoot, repoRoot, paths);
        return paths;
    }

    private static void WalkDirectory(string root, string current, HashSet<string> paths)
    {
        foreach (var file in Directory.EnumerateFiles(current))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!IsIgnoredPath(relative))
                paths.Add(relative);
        }

        foreach (var directory in Directory.EnumerateDirectories(current))
        {
            var name = Path.GetFileName(directory);
            if (!IgnoredDirectories.Contains(name))
                WalkDirectory(root, directory, paths);
        }
    }

    private static bool IsIgnoredPath(string relativePath)
    {
        foreach (var segment in relativePath.Split('/'))
        {
            if (IgnoredDirectories.Contains(segment))
                return true;
        }

        return false;
    }

    private static bool TryRunGit(string workingDirectory, out string stdout, params string[] arguments)
    {
        stdout = string.Empty;
        try
        {
            var startInfo = new ProcessStartInfo("git")
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var arg in arguments)
                startInfo.ArgumentList.Add(arg);

            using var process = Process.Start(startInfo);
            if (process is null)
                return false;

            stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit(15_000);
            return process.HasExited && process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
