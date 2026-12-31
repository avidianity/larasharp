using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using System.Collections.Concurrent;
using System.Text;

namespace Larasharp.Framework.Testing;

/// <summary>Stores uploads in memory and provides state, content, visibility, and directory assertions.</summary>
public sealed class FilesystemFake : IFilesystemDriver
{
    private readonly MemoryStorage files = new();
    private readonly ConcurrentQueue<(string Path, bool IsWrite, string Content)> history = new();

    /// <summary>Gets all currently stored file paths in ordinal order.</summary>
    public IReadOnlyList<string> Files => files.Paths;

    internal IReadOnlyList<(string Path, bool IsWrite, string Content)> History => [.. history];

    /// <summary>Replaces all registered default and named filesystem drivers with a shared fake.</summary>
    public static FilesystemFake Register(IServiceCollection services) =>
        FakeRegistration.RegisterShared<IFilesystemDriver, FilesystemFake>(services, new());

    /// <summary>Replaces a single named filesystem disk with a fake.</summary>
    public static FilesystemFake Register(IServiceCollection services, string disk) =>
        FakeRegistration.RegisterKeyed<IFilesystemDriver, FilesystemFake>(services, disk, new());

    /// <inheritdoc />
    public async Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
    {
        await files.PutAsync(path, content, visibility, cancellationToken).ConfigureAwait(false);
        Record(path, isWrite: true);
    }

    /// <inheritdoc />
    public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
    {
        Record(path, isWrite: false);
        return files.GetAsync(path, publicOnly, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        Record(path, isWrite: false);
        return files.ExistsAsync(path, cancellationToken);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken)
    {
        Record(path, isWrite: true);
        return files.DeleteAsync(path, cancellationToken);
    }

    private void Record(string path, bool isWrite) =>
        history.Enqueue((path, isWrite, files.TryGet(path, out var content, out _) ? Encoding.UTF8.GetString(content) : ""));

    /// <summary>Throws unless the file currently exists.</summary>
    public async Task AssertExistsAsync(string path, CancellationToken cancellationToken = default) =>
        FakeCheck.That(await files.ExistsAsync(path, cancellationToken).ConfigureAwait(false), $"Expected file '{path}'.");

    /// <summary>Throws unless the file currently exists with the expected UTF-8 text content.</summary>
    public Task AssertExistsAsync(string path, string expectedContent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedContent);
        return AssertExistsAsync(path, Encoding.UTF8.GetBytes(expectedContent), cancellationToken);
    }

    /// <summary>Throws unless the file currently exists with the expected byte content.</summary>
    public Task AssertExistsAsync(string path, byte[] expectedContent, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(expectedContent);
        cancellationToken.ThrowIfCancellationRequested();
        FakeCheck.That(files.TryGet(path, out var actual, out _), $"Expected file '{path}'.");
        FakeCheck.That(actual.AsSpan().SequenceEqual(expectedContent), $"File '{path}' content did not match.");
        return Task.CompletedTask;
    }

    /// <summary>Throws unless the file currently exists with the expected visibility.</summary>
    public Task AssertVisibilityAsync(string path, Visibility expected, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        FakeCheck.That(files.TryGet(path, out _, out var actual), $"Expected file '{path}'.");
        FakeCheck.That(actual == expected, $"Expected file '{path}' visibility {expected}, found {actual}.");
        return Task.CompletedTask;
    }

    /// <summary>Throws if the file currently exists.</summary>
    public async Task AssertMissingAsync(string path, CancellationToken cancellationToken = default) =>
        FakeCheck.That(!await files.ExistsAsync(path, cancellationToken).ConfigureAwait(false), $"Unexpected file '{path}'.");

    /// <summary>Throws if any file currently exists under the directory prefix.</summary>
    public void AssertDirectoryEmpty(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var prefix = directory.TrimEnd('/') + "/";
        FakeCheck.That(!Files.Any(path => path.StartsWith(prefix, StringComparison.Ordinal)),
            $"Expected directory '{directory}' to be empty.");
    }

    /// <summary>Throws if any file is currently stored.</summary>
    public void AssertEmpty() =>
        FakeCheck.That(Files.Count == 0, "Expected no stored files.");

    /// <summary>Throws unless the exact number of files are currently stored.</summary>
    public void AssertCount(int expected)
    {
        var actual = Files.Count;
        FakeCheck.That(actual == expected, $"Expected {expected} stored file(s), found {actual}.");
    }
}
