using Larasharp.Framework.Filesystem.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Larasharp.Framework.Filesystem.Drivers;

public sealed class AzureStorage(BlobContainerClient container) : IFilesystemDriver, IHealthCheck
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Health check translates Azure storage failures into Unhealthy status.")]
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var exists = await container.ExistsAsync(cancellationToken).ConfigureAwait(false);
            return exists.Value ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("The container does not exist. Create it, or check AZURE_STORAGE_CONTAINER.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return HealthCheckResult.Unhealthy(Describe(error), error);
        }
    }

    /// <summary>Leaves the message of the error out, because it can contain the address of the account.</summary>
    private static string Describe(Exception error) => error is Azure.RequestFailedException { Status: > 0 } refusal
        ? $"Azure Storage refused with status {refusal.Status.ToString(CultureInfo.InvariantCulture)}. Check AZURE_STORAGE_CONNECTION."
        : "Azure Storage does not answer. Check AZURE_STORAGE_CONNECTION.";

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

    public Task<(Stream Content, Visibility Visibility)?> GetWithVisibilityAsync(string path, CancellationToken cancellationToken) =>
        OpenWithVisibilityAsync(container.GetBlobClient(path), retryOnPrecondition: true, cancellationToken);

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

    private static async Task<(Stream Content, Visibility Visibility)?> OpenWithVisibilityAsync(
        BlobClient blob,
        bool retryOnPrecondition,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            var visibility = result.Value.Metadata.TryGetValue("visibility", out var access) && access == "public"
                ? Visibility.Public
                : Visibility.Private;
            var options = new BlobOpenReadOptions(false)
            {
                Conditions = new BlobRequestConditions { IfMatch = result.Value.ETag },
            };
            var stream = await blob.OpenReadAsync(options, cancellationToken).ConfigureAwait(false);
            return (stream, visibility);
        }
        catch (Azure.RequestFailedException error) when (error.ErrorCode == "BlobNotFound")
        {
            return null;
        }
        catch (Azure.RequestFailedException error) when (IsPreconditionFailure(error))
        {
            return retryOnPrecondition
                ? await OpenWithVisibilityAsync(blob, retryOnPrecondition: false, cancellationToken).ConfigureAwait(false)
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

    public Uri? TemporaryUrl(string path, DateTimeOffset expiresAt)
    {
        var blob = container.GetBlobClient(path);
        if (!blob.CanGenerateSasUri)
            return null;
        var builder = new global::Azure.Storage.Sas.BlobSasBuilder(global::Azure.Storage.Sas.BlobSasPermissions.Read, expiresAt)
        {
            BlobContainerName = container.Name,
            BlobName = path,
            Protocol = string.Equals(blob.Uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                ? global::Azure.Storage.Sas.SasProtocol.HttpsAndHttp
                : global::Azure.Storage.Sas.SasProtocol.Https,
        };
        return blob.GenerateSasUri(builder);
    }
}
