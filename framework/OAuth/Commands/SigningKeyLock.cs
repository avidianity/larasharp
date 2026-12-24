using System.Diagnostics;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>Lets one process at a time change the signing keys of an application.</summary>
/// <remarks>
/// The operating system drops the lock when its process ends, so a file that stays behind never blocks a later run.
/// The file stays, because removing it could give two processes a lock on two different files.
/// </remarks>
internal static class SigningKeyLock
{
    internal const string FileName = ".env.lock";

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    /// <exception cref="IOException">Another process holds the lock for longer than the patience.</exception>
    internal static async Task<FileStream> AcquireAsync(string root, TimeSpan patience, CancellationToken cancellationToken)
    {
        var path = Path.Combine(root, FileName);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when (File.Exists(path))
            {
                if (Stopwatch.GetElapsedTime(started) >= patience)
                    throw new IOException("Another command is changing the signing keys in .env. Try again when it has finished.", error);
            }

            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }
}
