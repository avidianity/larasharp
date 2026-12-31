using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class LocalStorageTests
{
    [Fact]
    public async Task ConcurrentDeletesReturnTrueOnlyOnce()
    {
        var root = Directory.CreateTempSubdirectory("local-delete-race-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var storage = new LocalStorage(root.FullName);
            for (var round = 0; round < 32; round++)
            {
                var path = $"race/{round}";
                using var payload = new MemoryStream([1, 2, 3]);
                await storage.PutAsync(path, payload, Visibility.Private, token);
                using var gate = new ManualResetEventSlim();
                var tasks = Enumerable.Range(0, 8)
                    .Select(_ => Task.Run(() =>
                    {
                        gate.Wait(token);
                        return storage.DeleteAsync(path, token);
                    }, token))
                    .ToArray();
                gate.Set();
                var results = await Task.WhenAll(tasks);
                Assert.Single(results, deleted => deleted);
            }

            Assert.Empty(root.GetFileSystemInfos());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task PayloadStreamSupportsLegacyReadAsyncAndDisposeAsync()
    {
        await WithPayloadStreamAsync(async (stream, token) =>
        {
            var readAsync = stream.GetType().GetMethod(nameof(Stream.ReadAsync), [typeof(byte[]), typeof(int), typeof(int), typeof(CancellationToken)]);
            var disposeAsync = stream.GetType().GetMethod(nameof(Stream.DisposeAsync), Type.EmptyTypes);
            Assert.Equal(stream.GetType(), readAsync?.DeclaringType);
            Assert.Equal(stream.GetType(), disposeAsync?.DeclaringType);
            var buffer = new byte[4];
#pragma warning disable CA1835 // The array overload is under test.
            var count = await stream.ReadAsync(buffer, 1, 2, token).ConfigureAwait(true);
#pragma warning restore CA1835
            Assert.Equal(2, count);
            Assert.Equal([0, 10, 20, 0], buffer);
            await stream.DisposeAsync().ConfigureAwait(true);
            Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        });
    }

    [Fact]
    public async Task PayloadStreamValidatesArgumentsAndUnsupportedOperations()
    {
        await WithPayloadStreamAsync(async (stream, token) =>
        {
            Assert.True(stream.CanRead);
            Assert.True(stream.CanSeek);
            Assert.False(stream.CanWrite);
#pragma warning disable CA1835 // The array overload is under test.
            await Assert.ThrowsAsync<ArgumentNullException>("buffer", () => stream.ReadAsync(null!, 0, 0, token)).ConfigureAwait(true);
#pragma warning restore CA1835
            Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);
            Assert.Throws<OverflowException>(() => stream.Position = long.MaxValue);
            Assert.Throws<ArgumentOutOfRangeException>("origin", () => stream.Seek(0, (SeekOrigin)99));
            Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
            Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
            Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));
            AssertSyncStreamOperations(stream);
            await stream.DisposeAsync().ConfigureAwait(true);
            await stream.DisposeAsync().ConfigureAwait(true);
        });
    }

    private static async Task WithPayloadStreamAsync(Func<Stream, CancellationToken, Task> assert)
    {
        var root = Directory.CreateTempSubdirectory("local-payload-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var storage = new LocalStorage(root.FullName);
            using var payload = new MemoryStream([10, 20, 30, 40]);
            await storage.PutAsync("doc", payload, Visibility.Public, token).ConfigureAwait(true);
            var stream = await storage.GetAsync("doc", publicOnly: true, token).ConfigureAwait(true);
            Assert.NotNull(stream);
            await assert(stream, token).ConfigureAwait(true);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static void AssertSyncStreamOperations(Stream stream)
    {
        var buffer = new byte[2];
        Assert.Equal(2, stream.Read(buffer, 0, 2));
        Assert.Equal([10, 20], buffer);
        stream.Flush();
        stream.Dispose();
        stream.Dispose();
    }

    [Fact]
    public async Task CheckRootThrowsWhenRootDirectoryIsDeleted()
    {
        var root = Directory.CreateTempSubdirectory("local-deleted-root-");
        var token = TestContext.Current.CancellationToken;
        var storage = new LocalStorage(root.FullName);
        root.Delete(true);
        await Assert.ThrowsAsync<IOException>(() => storage.ExistsAsync("doc", token));
        await Assert.ThrowsAsync<IOException>(() => storage.GetAsync("doc", publicOnly: false, token));
        await Assert.ThrowsAsync<IOException>(() => storage.DeleteAsync("doc", token));
    }

    [Fact]
    public async Task PutAsyncRejectsNullContent()
    {
        var root = Directory.CreateTempSubdirectory("local-null-content-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var storage = new LocalStorage(root.FullName);
            await Assert.ThrowsAsync<ArgumentNullException>("content", () => storage.PutAsync("doc", null!, Visibility.Private, token));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task OpenReturnsNullForCorruptedOrInvalidFlagFiles()
    {
        var root = Directory.CreateTempSubdirectory("local-corrupted-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var storage = new LocalStorage(root.FullName);
            using var payload = new MemoryStream([1, 2, 3]);
            await storage.PutAsync("empty", payload, Visibility.Public, token);
            var emptyFile = Assert.Single(root.GetFiles());
            await File.WriteAllBytesAsync(emptyFile.FullName, [], token);
            Assert.Null(await storage.GetAsync("empty", publicOnly: false, token));

            await File.WriteAllBytesAsync(emptyFile.FullName, [2, 1, 2], token);
            Assert.Null(await storage.GetAsync("empty", publicOnly: false, token));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task RejectsSymlinkAncestorsBeforeCreatingDirectoryAndSupportsWindowsPublishAndVisibility()
    {
        var baseDir = Directory.CreateTempSubdirectory("local-hardening-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                var targetDir = baseDir.CreateSubdirectory("real-target");
                var linkPath = Path.Join(baseDir.FullName, "link-dir");
                Directory.CreateSymbolicLink(linkPath, targetDir.FullName);

                var nestedUnderLink = Path.Join(linkPath, "should-not-be-created");
                Assert.Throws<IOException>(() => new LocalStorage(nestedUnderLink));
                Assert.False(Directory.Exists(Path.Join(targetDir.FullName, "should-not-be-created")));
                Assert.Throws<IOException>(() => new LocalStorage(linkPath));
            }

            var filePath = Path.Join(baseDir.FullName, "regular-file");
            await File.WriteAllBytesAsync(filePath, [1], token);
            Assert.Throws<IOException>(() => new LocalStorage(filePath));

            var storageDir = baseDir.CreateSubdirectory("store");
            var storage = new LocalStorage(storageDir.FullName);

            // PublishWindows handles fresh destination, existing open reader, and failed move rollback.
            var targetFile = Path.Join(storageDir.FullName, "win-target");
            var temp1 = Path.Join(storageDir.FullName, "tmp1");
            await File.WriteAllBytesAsync(temp1, [1, 2, 3], token);
            storage.PublishWindows(temp1, targetFile);
            Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(targetFile, token));

            var temp2 = Path.Join(storageDir.FullName, "tmp2");
            await File.WriteAllBytesAsync(temp2, [4, 5, 6], token);
            using (var openReader = new FileStream(targetFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                storage.PublishWindows(temp2, targetFile);
                Assert.Equal(1, openReader.ReadByte());
            }
            Assert.Equal([4, 5, 6], await File.ReadAllBytesAsync(targetFile, token));

            // When replacement source is missing, PublishWindows restores the previous destination.
            Assert.Throws<FileNotFoundException>(() =>
                storage.PublishWindows(Path.Join(storageDir.FullName, "missing-temp"), targetFile));
            Assert.Equal([4, 5, 6], await File.ReadAllBytesAsync(targetFile, token));

            // GetWithVisibilityAsync reads visibility atomically in one open.
            using var pubPayload = new MemoryStream([9]);
            await storage.PutAsync("pub", pubPayload, Visibility.Public, token);
            using var privPayload = new MemoryStream([8]);
            await storage.PutAsync("priv", privPayload, Visibility.Private, token);

            var pubResult = await storage.GetWithVisibilityAsync("pub", token);
            Assert.NotNull(pubResult);
            await using (pubResult.Value.Content.ConfigureAwait(true))
                Assert.Equal(Visibility.Public, pubResult.Value.Visibility);

            var privResult = await storage.GetWithVisibilityAsync("priv", token);
            Assert.NotNull(privResult);
            await using (privResult.Value.Content.ConfigureAwait(true))
                Assert.Equal(Visibility.Private, privResult.Value.Visibility);

            Assert.Null(await storage.GetWithVisibilityAsync("missing", token));

            // Deleting a file while a reader holds it open succeeds and the reader can still read its payload.
            using var openPayload = new MemoryStream([42, 43]);
            await storage.PutAsync("open-delete", openPayload, Visibility.Private, token);
            var openStream = await storage.GetAsync("open-delete", publicOnly: false, token);
            Assert.NotNull(openStream);
            await using (openStream.ConfigureAwait(true))
            {
                Assert.True(await storage.DeleteAsync("open-delete", token));
                Assert.False(await storage.ExistsAsync("open-delete", token));
                Assert.Equal(42, openStream.ReadByte());
            }
        }
        finally
        {
            baseDir.Delete(true);
        }
    }
}
