namespace Larasharp.Platform.Filesystem;

public abstract class StorageBackend
{
    internal abstract Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken);
    internal abstract Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken);
    internal abstract Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);
    internal abstract Task<bool> DeleteAsync(string path, CancellationToken cancellationToken);
}
