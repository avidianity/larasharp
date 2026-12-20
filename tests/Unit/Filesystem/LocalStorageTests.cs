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
        var root = Directory.CreateTempSubdirectory("local-payload-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var storage = new LocalStorage(root.FullName);
            using var payload = new MemoryStream([10, 20, 30, 40]);
            await storage.PutAsync("doc", payload, Visibility.Public, token);
            var stream = await storage.GetAsync("doc", publicOnly: true, token);
            Assert.NotNull(stream);
            var readAsync = stream.GetType().GetMethod(nameof(Stream.ReadAsync), [typeof(byte[]), typeof(int), typeof(int), typeof(CancellationToken)]);
            var disposeAsync = stream.GetType().GetMethod(nameof(Stream.DisposeAsync), Type.EmptyTypes);
            Assert.Equal(stream.GetType(), readAsync?.DeclaringType);
            Assert.Equal(stream.GetType(), disposeAsync?.DeclaringType);
            var buffer = new byte[4];
#pragma warning disable CA1835
            var count = await stream.ReadAsync(buffer, 1, 2, token);
#pragma warning restore CA1835
            Assert.Equal(2, count);
            Assert.Equal([0, 10, 20, 0], buffer);
            await stream.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        }
        finally
        {
            root.Delete(true);
        }
    }
}
