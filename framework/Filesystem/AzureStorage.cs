using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Larasharp.Platform.Filesystem;

public sealed class AzureStorage(BlobContainerClient container) : StorageBackend
{
    internal override async Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
    {
        var options = new BlobUploadOptions
        {
            Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["visibility"] = visibility == Visibility.Public ? "public" : "private",
            },
        };
        await container.GetBlobClient(path).UploadAsync(content, options, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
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

    internal override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(path).ExistsAsync(cancellationToken).ConfigureAwait(false)).Value;

    internal override async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(path).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
}
