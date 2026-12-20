using Larasharp.Framework.Filesystem.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Larasharp.Framework.Filesystem.Drivers;

public sealed class AzureStorage(BlobContainerClient container) : IFilesystemDriver, IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var exists = await container.ExistsAsync(cancellationToken).ConfigureAwait(false);
        return exists.Value ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }

    public async Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var options = new BlobUploadOptions
        {
            Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["visibility"] = visibility == Visibility.Public ? "public" : "private",
            },
        };
        await container.GetBlobClient(path).UploadAsync(content, options, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
    {
        try
        {
            var response = await container.GetBlobClient(path)
                .DownloadStreamingAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            var blob = response.Value;
            if (!publicOnly || (blob.Details.Metadata.TryGetValue("visibility", out var access) && access == "public"))
            {
                return blob.Content;
            }

            blob.Dispose();
            return null;
        }
        catch (Azure.RequestFailedException error) when (error.ErrorCode == "BlobNotFound")
        {
            return null;
        }
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(path).ExistsAsync(cancellationToken).ConfigureAwait(false)).Value;

    public async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(path).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
}
