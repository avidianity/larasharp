using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Filesystem.Drivers;

public sealed class MemoryStorage : IFilesystemDriver, ISingleServerOnly
{
    private readonly ConcurrentDictionary<string, (byte[] Content, Visibility Access)> files = new(StringComparer.Ordinal);

    public string SingleServerReason => "MemoryStorage keeps uploaded files in process memory.";
    public string SingleServerFix => "Set FILESYSTEM_DISK=azure, register a shared IFilesystemDriver, or set FILESYSTEM_DISK=local with FILESYSTEM_SHARED=true on a shared filesystem.";

    public async Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        files[path] = (buffer.ToArray(), visibility);
    }

    public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var readable = files.TryGetValue(path, out var file) && (!publicOnly || file.Access == Visibility.Public);
        return Task.FromResult<Stream?>(readable ? new MemoryStream(file.Content, false) : null);
    }

    public Task<(Stream Content, Visibility Visibility)?> GetWithVisibilityAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<(Stream Content, Visibility Visibility)?>(
            files.TryGetValue(path, out var file) ? (new MemoryStream(file.Content, false), file.Access) : null);
    }

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(files.ContainsKey(path));
    }

    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(files.TryRemove(path, out _));
    }

    internal IReadOnlyList<string> Paths => [.. files.Keys.Order(StringComparer.Ordinal)];

    internal bool TryGet(string path, out byte[] content, out Visibility visibility)
    {
        if (files.TryGetValue(path, out var entry))
        {
            content = entry.Content;
            visibility = entry.Access;
            return true;
        }
        content = [];
        visibility = Visibility.Private;
        return false;
    }
}
