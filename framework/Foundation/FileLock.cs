using System.Diagnostics;

namespace Larasharp.Framework.Foundation;

/// <summary>Lets one process at a time change files, with a file that it keeps open.</summary>
/// <remarks>
/// The operating system drops the lock when its process ends, so a file that stays behind never blocks a later run.
/// The file stays, because removing it could give two processes a lock on two different files.
/// </remarks>
internal static class FileLock
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    /// <summary>Waits for the lock. The caller holds it until it disposes the file.</summary>
    /// <param name="path">The file, in a folder that exists.</param>
    /// <param name="patience">The longest time to wait for another process.</param>
    /// <param name="cancellationToken">Stops the wait.</param>
    /// <returns>The open file, or null when another process holds the lock for longer than the patience.</returns>
    internal static async Task<FileStream?> TryAcquireAsync(string path, TimeSpan patience, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                if (Stopwatch.GetElapsedTime(started) >= patience)
                    return null;
            }

            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }
}
