using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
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
            [() => throw new Azure.RequestFailedException(412, "Condition not met", errorCode, null), () => new MemoryStream([9])]);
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
        var blob = new FakeBlobClient(
            [PublicProps("\"v1\""), PrivateProps("\"v2\"")],
            [() => throw new Azure.RequestFailedException(412, "Condition not met", "ConditionNotMet", null)]);
        var storage = new AzureStorage(new FakeContainerClient(blob));
        using var result = await storage.GetAsync("report", publicOnly: true, TestContext.Current.CancellationToken);
        Assert.Null(result);
        Assert.Equal(2, blob.PropertyCalls);
        Assert.Equal(1, blob.OpenCalls);
    }

    [Fact]
    public async Task PublicGetReturnsNullWhenPreconditionFailureRepeats()
    {
        var blob = new FakeBlobClient(
            [PublicProps("\"v1\""), PublicProps("\"v2\"")],
            [
                () => throw new Azure.RequestFailedException(412, "Condition not met", "ConditionNotMet", null),
                () => throw new Azure.RequestFailedException(412, "Condition not met", "ConditionNotMet", null),
            ]);
        var storage = new AzureStorage(new FakeContainerClient(blob));
        using var result = await storage.GetAsync("report", publicOnly: true, TestContext.Current.CancellationToken);
        Assert.Null(result);
        Assert.Equal(2, blob.PropertyCalls);
        Assert.Equal(2, blob.OpenCalls);
    }

    private static BlobProperties PublicProps(string etag) =>
        BlobsModelFactory.BlobProperties(eTag: new Azure.ETag(etag), metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["visibility"] = "public" });

    private static BlobProperties PrivateProps(string etag) =>
        BlobsModelFactory.BlobProperties(eTag: new Azure.ETag(etag), metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["visibility"] = "private" });

    private sealed class FakeContainerClient(BlobClient blob, bool exists = true) : BlobContainerClient
    {
        public override BlobClient GetBlobClient(string blobName) => blob;

        public override Task<Azure.Response<bool>> ExistsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Azure.Response.FromValue(exists, null!));
    }

    private sealed class FakeBlobClient(BlobProperties[] properties, Func<Stream>[] opens) : BlobClient
    {
        public int PropertyCalls { get; private set; }
        public int OpenCalls { get; private set; }

        public override Task<Azure.Response<BlobProperties>> GetPropertiesAsync(BlobRequestConditions? conditions = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Azure.Response.FromValue(properties[PropertyCalls++], null!));

        public override Task<Stream> OpenReadAsync(BlobOpenReadOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(opens[OpenCalls++]());
    }
}
