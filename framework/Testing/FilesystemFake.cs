using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;

namespace Larasharp.Framework.Testing;

/// <summary>Stores uploads in memory and checks their current presence without reading their contents.</summary>
public sealed class FilesystemFake : IFilesystemDriver
{
    private readonly MemoryStorage files = new();

    public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) =>
        files.PutAsync(path, content, visibility, cancellationToken);

    public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) =>
        files.GetAsync(path, publicOnly, cancellationToken);

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
        files.ExistsAsync(path, cancellationToken);

    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) =>
        files.DeleteAsync(path, cancellationToken);

    public async Task AssertExistsAsync(string path, CancellationToken cancellationToken = default) =>
        FakeCheck.That(await ExistsAsync(path, cancellationToken).ConfigureAwait(false), $"Expected file '{path}'.");

    public async Task AssertMissingAsync(string path, CancellationToken cancellationToken = default) =>
        FakeCheck.That(!await ExistsAsync(path, cancellationToken).ConfigureAwait(false), $"Unexpected file '{path}'.");
}
