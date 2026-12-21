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

    public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) =>
        OpenAsync(container.GetBlobClient(path), publicOnly, retryOnPrecondition: publicOnly, cancellationToken);

    private static async Task<Stream?> OpenAsync(BlobClient blob, bool publicOnly, bool retryOnPrecondition, CancellationToken cancellationToken)
    {
        try
        {
            var options = await ReadOptionsAsync(blob, publicOnly, cancellationToken).ConfigureAwait(false);
            return options is null ? null : await blob.OpenReadAsync(options, cancellationToken).ConfigureAwait(false);
        }
        catch (Azure.RequestFailedException error) when (error.ErrorCode == "BlobNotFound")
        {
            return null;
        }
        catch (Azure.RequestFailedException error) when (publicOnly && IsPreconditionFailure(error))
        {
            return retryOnPrecondition
                ? await OpenAsync(blob, publicOnly, retryOnPrecondition: false, cancellationToken).ConfigureAwait(false)
                : null;
        }
    }

    private static async Task<BlobOpenReadOptions?> ReadOptionsAsync(BlobClient blob, bool publicOnly, CancellationToken cancellationToken)
    {
        var options = new BlobOpenReadOptions(false);
        if (!publicOnly)
            return options;

        var result = await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Value.Metadata.TryGetValue("visibility", out var access) || access != "public")
            return null;

        options.Conditions = new BlobRequestConditions { IfMatch = result.Value.ETag };
        return options;
    }

    private static bool IsPreconditionFailure(Azure.RequestFailedException error) =>
        error.ErrorCode == "ConditionNotMet" || error.Status == 412;

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(path).ExistsAsync(cancellationToken).ConfigureAwait(false)).Value;

    public async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(path).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
}
