using System.Collections.Immutable;
using System.Data.Common;
using System.Diagnostics;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Coordinates in-process and cross-process migration locking for SQLite databases.</summary>
internal sealed class SqliteMigrationLock : IDisposable
{
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WaitingLogThreshold = TimeSpan.FromMilliseconds(500);
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    private static readonly Lock ProcessGatesLock = new();
    private static readonly Dictionary<string, GateEntry> ProcessGates = new(PathComparer);
    private static readonly ImmutableHashSet<string> EmptyHeldKeys = ImmutableHashSet.Create<string>(PathComparer);
    private static readonly AsyncLocal<ImmutableHashSet<string>?> HeldKeys = new();

    private readonly SemaphoreSlim gate;
    private readonly FileStream? lockFile;
    private readonly Action? onReleased;
    private int released;

    private SqliteMigrationLock(SemaphoreSlim gate, FileStream? lockFile, Action? onReleased = null)
    {
        this.gate = gate;
        this.lockFile = lockFile;
        this.onReleased = onReleased;
    }

    internal static bool HasProcessGateForFile(string filePath)
    {
        var lockPath = ResolveLockPath(filePath);
        lock (ProcessGatesLock)
            return ProcessGates.ContainsKey(lockPath);
    }

    internal static bool IsHeldByCurrentFlow(DbDataSource dataSource) =>
        dataSource is SqliteDataSource sqlite
        && HeldKeys.Value is { } keys
        && keys.Contains(GetLockKey(sqlite));

    internal static async Task<T> RunWithLockAsync<T>(
        DbDataSource dataSource,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken)
    {
        using var migrationLock = await AcquireAsync(dataSource, DefaultTimeout, cancellationToken).ConfigureAwait(false);
        var key = GetLockKey((SqliteDataSource)dataSource);
        var previous = HeldKeys.Value;
        HeldKeys.Value = (previous ?? EmptyHeldKeys).Add(key);
        try
        {
            return await work(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            HeldKeys.Value = previous;
        }
    }

    private static string GetLockKey(SqliteDataSource sqlite) =>
        sqlite.FilePath is not null
            ? ResolveLockPath(sqlite.FilePath)
            : $"memory:{sqlite.ConnectionString}";

    private static string ResolveLockPath(string filePath) =>
        ResolveCanonicalPath(filePath) + ".migrate.lock";

    private static string ResolveCanonicalPath(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        var resolved = ResolveFileLink(fullPath);
        var parent = Path.GetDirectoryName(resolved);
        if (string.IsNullOrEmpty(parent))
            return resolved;
        var resolvedParent = ResolveDirectoryPath(parent);
        return Path.Combine(resolvedParent, Path.GetFileName(resolved));
    }

    private static string ResolveFileLink(string fullPath)
    {
        try
        {
            if (File.ResolveLinkTarget(fullPath, returnFinalTarget: true) is { } target)
                return Path.GetFullPath(target.FullName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Non-existent file or inaccessible link falls back to the normalized full path.
        }
        return fullPath;
    }

    private static string ResolveDirectoryPath(string directory)
    {
        var trailing = new Stack<string>();
        var current = directory;
        while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
        {
            var name = Path.GetFileName(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                break;
            trailing.Push(name);
            current = parent;
        }

        var resolved = ResolveExistingDirectoryAncestors(current);
        while (trailing.Count > 0)
            resolved = Path.Combine(resolved, trailing.Pop());
        return resolved;
    }

    private static string ResolveExistingDirectoryAncestors(string existingDir)
    {
        if (string.IsNullOrEmpty(existingDir) || !Directory.Exists(existingDir))
            return existingDir;
        try
        {
            if (Directory.ResolveLinkTarget(existingDir, returnFinalTarget: true) is { } target)
                return ResolveExistingDirectoryAncestors(Path.GetFullPath(target.FullName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return existingDir;
        }
        var parent = Path.GetDirectoryName(existingDir);
        if (string.IsNullOrEmpty(parent) || string.Equals(parent, existingDir, StringComparison.Ordinal))
            return existingDir;
        var resolvedParent = ResolveExistingDirectoryAncestors(parent);
        return string.Equals(resolvedParent, parent, StringComparison.Ordinal)
            ? existingDir
            : Path.Combine(resolvedParent, Path.GetFileName(existingDir));
    }

    internal static Task<SqliteMigrationLock> AcquireAsync(DbDataSource dataSource, CancellationToken cancellationToken) =>
        AcquireAsync(dataSource, DefaultTimeout, cancellationToken);

    internal static async Task<SqliteMigrationLock> AcquireAsync(
        DbDataSource dataSource,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (dataSource is not SqliteDataSource sqlite)
            throw new InvalidOperationException("SQLite migration locking requires a SqliteDataSource.");

        if (IsHeldByCurrentFlow(dataSource))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                "The SQLite migration lock is already held by the current operation. Do not invoke MigrationRunner recursively from inside a seeder or migration."));
        }

        sqlite.EnsureReadable();

        var started = Stopwatch.GetTimestamp();
        if (sqlite.FilePath is null)
        {
            if (!await sqlite.MigrationGate.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
                throw CreateTimeoutException();
            return new SqliteMigrationLock(sqlite.MigrationGate, lockFile: null);
        }

        var lockPath = ResolveLockPath(sqlite.FilePath);
        var parent = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var entry = RentGate(lockPath);
        var acquired = false;
        try
        {
            if (!await entry.Semaphore.WaitAsync(timeout, cancellationToken).ConfigureAwait(false))
                throw CreateTimeoutException();
            acquired = true;
            var stream = await AcquireFileLockAsync(lockPath, started, timeout, cancellationToken).ConfigureAwait(false);
            return new SqliteMigrationLock(entry.Semaphore, stream, () => ReturnGate(lockPath, entry));
        }
        catch
        {
            if (acquired)
                entry.Semaphore.Release();
            ReturnGate(lockPath, entry);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref released, 1) != 0)
            return;
        try
        {
            lockFile?.Dispose();
        }
        finally
        {
            gate.Release();
            onReleased?.Invoke();
        }
    }

    private static GateEntry RentGate(string lockPath)
    {
        lock (ProcessGatesLock)
        {
            if (!ProcessGates.TryGetValue(lockPath, out var entry))
            {
                entry = new GateEntry();
                ProcessGates[lockPath] = entry;
            }
            entry.RefCount++;
            return entry;
        }
    }

    private static void ReturnGate(string lockPath, GateEntry entry)
    {
        var dispose = false;
        lock (ProcessGatesLock)
        {
            entry.RefCount--;
            if (entry.RefCount == 0)
            {
                ProcessGates.Remove(lockPath);
                dispose = true;
            }
        }
        if (dispose)
            entry.Semaphore.Dispose();
    }

    private sealed class GateEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount;
    }

    private static async Task<FileStream> AcquireFileLockAsync(
        string lockPath,
        long started,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMilliseconds(20);
        var loggedWaiting = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when (IsSharingViolation(error))
            {
                (delay, loggedWaiting) = await WaitBeforeRetryAsync(started, timeout, delay, loggedWaiting, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<(TimeSpan NextDelay, bool LoggedWaiting)> WaitBeforeRetryAsync(
        long started,
        TimeSpan timeout,
        TimeSpan delay,
        bool loggedWaiting,
        CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        if (elapsed >= timeout)
            throw CreateTimeoutException();
        if (!loggedWaiting && elapsed >= WaitingLogThreshold)
        {
            Trace.TraceInformation("Waiting for SQLite migration lock...");
            loggedWaiting = true;
        }
        var remaining = timeout - elapsed;
        await Task.Delay(delay < remaining ? delay : remaining, cancellationToken).ConfigureAwait(false);
        var nextDelay = delay < TimeSpan.FromMilliseconds(100) ? delay + TimeSpan.FromMilliseconds(20) : delay;
        return (nextDelay, loggedWaiting);
    }

    internal static bool IsSharingViolation(IOException exception)
    {
        if (exception.GetType() != typeof(IOException))
            return false;
        if (OperatingSystem.IsWindows())
            return exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);
        var expectedErrno = OperatingSystem.IsMacOS() ? 35 : 11;
        return exception.HResult == expectedErrno
            || exception.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase);
    }

    private static TimeoutException CreateTimeoutException() =>
        MigrationFailure.MarkSafe(new TimeoutException(
            "Timed out waiting for the SQLite migration lock. Another migration process may still be running."));
}
