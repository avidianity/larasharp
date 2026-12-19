using System.Collections.Concurrent;

namespace Larasharp.Platform.Filesystem;

public sealed class MemoryStorage : StorageBackend
{
    private readonly ConcurrentDictionary<string, (byte[] Content, Visibility Access)> files = new(StringComparer.Ordinal);

    internal override async Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        files[path] = (buffer.ToArray(), visibility);
    }

    internal override Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var readable = files.TryGetValue(path, out var file) && (!publicOnly || file.Access == Visibility.Public);
        return Task.FromResult<Stream?>(readable ? new MemoryStream(file.Content, false) : null);
    }

    internal override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(files.ContainsKey(path));
    }

    internal override Task<bool> DeleteAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(files.TryRemove(path, out _));
    }
}
