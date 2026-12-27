using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.OAuth.Commands;

/// <summary>Lets one process at a time change the signing keys of an application.</summary>
internal static class SigningKeyLock
{
    internal const string FileName = ".env.lock";

    /// <exception cref="IOException">Another process holds the lock for longer than the patience.</exception>
    internal static async Task<FileStream> AcquireAsync(string root, TimeSpan patience, CancellationToken cancellationToken) =>
        await FileLock.TryAcquireAsync(Path.Combine(root, FileName), patience, cancellationToken).ConfigureAwait(false)
        ?? throw new IOException("Another command is changing the signing keys in .env. Try again when it has finished.");
}
