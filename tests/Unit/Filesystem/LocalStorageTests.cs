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
#pragma warning disable CA1835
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
#pragma warning disable CA1835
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
}
