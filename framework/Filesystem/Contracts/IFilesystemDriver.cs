namespace Larasharp.Framework.Filesystem.Contracts;

public interface IFilesystemDriver
{
    Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken);
    Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken);
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(string path, CancellationToken cancellationToken);

    Uri? TemporaryUrl(string path, DateTimeOffset expiresAt) => null;

    async Task<(Stream Content, Visibility Visibility)?> GetWithVisibilityAsync(string path, CancellationToken cancellationToken)
    {
        var publicStream = await GetAsync(path, publicOnly: true, cancellationToken).ConfigureAwait(false);
        if (publicStream is not null)
            return (publicStream, Visibility.Public);
        var privateStream = await GetAsync(path, publicOnly: false, cancellationToken).ConfigureAwait(false);
        return privateStream is null ? null : (privateStream, Visibility.Private);
    }
}
