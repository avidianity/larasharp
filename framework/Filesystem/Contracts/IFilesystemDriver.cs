namespace Larasharp.Framework.Filesystem.Contracts;

public interface IFilesystemDriver
{
    Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken);
    Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken);
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(string path, CancellationToken cancellationToken);
}
