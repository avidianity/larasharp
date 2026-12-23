using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class AzureStorageTests
{
    [Theory]
    [InlineData("ConditionNotMet", true)]
    [InlineData("OtherCode", false)]
    public async Task PublicGetRetriesOnceOnPreconditionFailureAndReturnsUpdatedPublicBlob(string errorCode, bool containerExists)
    {
        var blob = new FakeBlobClient(
            [PublicProps("\"v1\""), PublicProps("\"v2\"")],
            [() => throw new global::Azure.RequestFailedException(412, "Condition not met", errorCode, null), () => new MemoryStream([9])]);
        var storage = new AzureStorage(new FakeContainerClient(blob, containerExists));
        using var result = await storage.GetAsync("report", publicOnly: true, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(9, result.ReadByte());
        Assert.Equal(2, blob.PropertyCalls);
        Assert.Equal(2, blob.OpenCalls);
        var health = await storage.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        Assert.Equal(containerExists ? HealthStatus.Healthy : HealthStatus.Unhealthy, health.Status);
    }

    [Fact]
    public async Task PublicGetReturnsNullWhenPreconditionRetrySeesPrivateBlob()
    {
        await AssertPreconditionReturnsNullAsync(
            [PublicProps("\"v1\""), PrivateProps("\"v2\"")],
            [() => throw new global::Azure.RequestFailedException(412, "Condition not met", "ConditionNotMet", null)],
            expectedOpens: 1);
    }

    [Fact]
    public async Task PublicGetReturnsNullWhenPreconditionFailureRepeats()
    {
        await AssertPreconditionReturnsNullAsync(
            [PublicProps("\"v1\""), PublicProps("\"v2\"")],
            [
                () => throw new global::Azure.RequestFailedException(412, "Condition not met", "ConditionNotMet", null),
                () => throw new global::Azure.RequestFailedException(412, "Condition not met", "ConditionNotMet", null),
            ],
            expectedOpens: 2);
    }

    private static async Task AssertPreconditionReturnsNullAsync(BlobProperties[] props, Func<Stream>[] opens, int expectedOpens)
    {
        var blob = new FakeBlobClient(props, opens);
        var storage = new AzureStorage(new FakeContainerClient(blob));
        using var result = await storage.GetAsync("report", publicOnly: true, TestContext.Current.CancellationToken).ConfigureAwait(false);
        Assert.Null(result);
        Assert.Equal(2, blob.PropertyCalls);
        Assert.Equal(expectedOpens, blob.OpenCalls);
    }

    [Fact]
    public async Task HealthCheckReturnsUnhealthyOnAzureErrorsAndGetWithVisibilityReadsAtomically()
    {
        var token = TestContext.Current.CancellationToken;
        var failingContainer = new FakeContainerClient(
            new FakeBlobClient([], []),
            existsError: new global::Azure.RequestFailedException(503, "Service unavailable"));
        var failingStorage = new AzureStorage(failingContainer);
        var unhealthy = await failingStorage.CheckHealthAsync(new HealthCheckContext(), token);
        Assert.Equal(HealthStatus.Unhealthy, unhealthy.Status);
        Assert.IsType<global::Azure.RequestFailedException>(unhealthy.Exception);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var cancelledContainer = new FakeContainerClient(
            new FakeBlobClient([], []),
            existsError: new OperationCanceledException(cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new AzureStorage(cancelledContainer).CheckHealthAsync(new HealthCheckContext(), cancelled.Token));

        var blob = new FakeBlobClient(
            [PrivateProps("\"e1\""), PublicProps("\"e2\""), PublicProps("\"e3\"")],
            [
                () => new MemoryStream([1]),
                () => throw new global::Azure.RequestFailedException(412, "Precondition", "ConditionNotMet", null),
                () => new MemoryStream([2]),
            ]);
        var storage = new AzureStorage(new FakeContainerClient(blob));
        var first = await storage.GetWithVisibilityAsync("p1", token);
        Assert.NotNull(first);
        await using (first.Value.Content.ConfigureAwait(true))
            Assert.Equal(Visibility.Private, first.Value.Visibility);

        var second = await storage.GetWithVisibilityAsync("p2", token);
        Assert.NotNull(second);
        await using (second.Value.Content.ConfigureAwait(true))
            Assert.Equal(Visibility.Public, second.Value.Visibility);

        var notFoundBlob = new FakeBlobClient(
            [PublicProps("\"e4\"")],
            [() => throw new global::Azure.RequestFailedException(404, "Not found", "BlobNotFound", null)]);
        Assert.Null(await new AzureStorage(new FakeContainerClient(notFoundBlob)).GetWithVisibilityAsync("missing", token));

        var repeated412Blob = new FakeBlobClient(
            [PublicProps("\"e5\""), PublicProps("\"e6\"")],
            [
                () => throw new global::Azure.RequestFailedException(412, "Precondition", "ConditionNotMet", null),
                () => throw new global::Azure.RequestFailedException(412, "Precondition", "ConditionNotMet", null),
            ]);
        Assert.Null(await new AzureStorage(new FakeContainerClient(repeated412Blob)).GetWithVisibilityAsync("raced", token));

        var serverErrorBlob = new FakeBlobClient(
            [PublicProps("\"e7\"")],
            [() => throw new global::Azure.RequestFailedException(500, "Server error", "InternalError", null)]);
        await Assert.ThrowsAsync<global::Azure.RequestFailedException>(() =>
            new AzureStorage(new FakeContainerClient(serverErrorBlob)).GetWithVisibilityAsync("boom", token));

        // Cover PutAsync, ExistsAsync, DeleteAsync, and GetAsync(publicOnly: false) not-found branch.
        var rwBlob = new FakeBlobClient([], [() => throw new global::Azure.RequestFailedException(404, "Not found", "BlobNotFound", null)]);
        var rwStorage = new AzureStorage(new FakeContainerClient(rwBlob));
        using var payload = new MemoryStream([1, 2, 3]);
        await rwStorage.PutAsync("doc", payload, Visibility.Public, token);
        await rwStorage.PutAsync("priv", payload, Visibility.Private, token);
        Assert.Equal("public", rwBlob.UploadedVisibilities[0]);
        Assert.Equal("private", rwBlob.UploadedVisibilities[1]);
        Assert.True(await rwStorage.ExistsAsync("doc", token));
        Assert.True(await rwStorage.DeleteAsync("doc", token));
        Assert.Null(await rwStorage.GetAsync("missing", publicOnly: false, token));
    }

    [Fact]
    public void TemporaryUrlGeneratesAzureSasUriForSharedKeyAndFallsBackWhenUnsupported()
    {
        var key = Convert.ToBase64String(new byte[64]);
        var azuriteConn = $"DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey={key};BlobEndpoint=http://127.0.0.1:10000/devstoreaccount1;";
        var prodConn = $"DefaultEndpointsProtocol=https;AccountName=prodacct;AccountKey={key};EndpointSuffix=core.windows.net;";

        var azuriteStorage = new AzureStorage(new BlobContainerClient(azuriteConn, "uploads"));
        var disk = new StorageDisk(
            azuriteStorage,
            new Uri("https://app.example.test/files/"),
            new byte[32],
            () => DateTimeOffset.UtcNow);
        var azuriteSas = disk.DirectTemporaryUrl("reports/q1.pdf", TimeSpan.FromMinutes(10));
        Assert.Equal("http", azuriteSas.Scheme);
        Assert.Contains("sig=", azuriteSas.Query, StringComparison.Ordinal);
        Assert.Contains("spr=https,http", Uri.UnescapeDataString(azuriteSas.Query), StringComparison.Ordinal);
        Assert.StartsWith("https://app.example.test/files/reports/q1.pdf?expires=", disk.TemporaryUrl("reports/q1.pdf", TimeSpan.FromMinutes(10)).AbsoluteUri, StringComparison.Ordinal);

        var prodStorage = new AzureStorage(new BlobContainerClient(prodConn, "uploads"));
        var prodSas = prodStorage.TemporaryUrl("reports/q1.pdf", DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.NotNull(prodSas);
        Assert.Equal("https", prodSas.Scheme);
        Assert.Contains("spr=https", prodSas.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("spr=https,http", Uri.UnescapeDataString(prodSas.Query), StringComparison.Ordinal);

        var unsignedStorage = new AzureStorage(new BlobContainerClient(new Uri("https://example.blob.core.windows.net/uploads")));
        Assert.Null(unsignedStorage.TemporaryUrl("reports/q1.pdf", DateTimeOffset.UtcNow.AddMinutes(10)));
        var fallbackDisk = new StorageDisk(
            unsignedStorage,
            new Uri("https://app.example.test/files/"),
            new byte[32],
            () => DateTimeOffset.UtcNow);
        var fallbackUrl = fallbackDisk.DirectTemporaryUrl("reports/q1.pdf", TimeSpan.FromMinutes(10));
        Assert.StartsWith("https://app.example.test/files/reports/q1.pdf?expires=", fallbackUrl.AbsoluteUri, StringComparison.Ordinal);
    }

    private static BlobProperties PublicProps(string etag) =>
        BlobsModelFactory.BlobProperties(eTag: new global::Azure.ETag(etag), metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["visibility"] = "public" });

    private static BlobProperties PrivateProps(string etag) =>
        BlobsModelFactory.BlobProperties(eTag: new global::Azure.ETag(etag), metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["visibility"] = "private" });

    private sealed class FakeContainerClient(BlobClient blob, bool exists = true, Exception? existsError = null) : BlobContainerClient
    {
        public override BlobClient GetBlobClient(string blobName) => blob;

        public override Task<global::Azure.Response<bool>> ExistsAsync(CancellationToken cancellationToken = default) =>
            existsError is not null
                ? Task.FromException<global::Azure.Response<bool>>(existsError)
                : Task.FromResult(global::Azure.Response.FromValue(exists, null!));
    }

    private sealed class FakeBlobClient(BlobProperties[] properties, Func<Stream>[] opens) : BlobClient
    {
        public int PropertyCalls { get; private set; }
        public int OpenCalls { get; private set; }
        public List<string> UploadedVisibilities { get; } = [];

        public override Task<global::Azure.Response<BlobProperties>> GetPropertiesAsync(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(global::Azure.Response.FromValue(properties[PropertyCalls++], null!));

        public override Task<Stream> OpenReadAsync(BlobOpenReadOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(opens[OpenCalls++]());

        public override Task<global::Azure.Response<BlobContentInfo>> UploadAsync(Stream content, BlobUploadOptions options, CancellationToken cancellationToken = default)
        {
            UploadedVisibilities.Add(options.Metadata["visibility"]);
            return Task.FromResult(global::Azure.Response.FromValue<BlobContentInfo>(null!, null!));
        }

        public override Task<global::Azure.Response<bool>> ExistsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(global::Azure.Response.FromValue(true, null!));

        public override Task<global::Azure.Response<bool>> DeleteIfExistsAsync(DeleteSnapshotsOption snapshotsOption = DeleteSnapshotsOption.None, BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(global::Azure.Response.FromValue(true, null!));
    }
}
