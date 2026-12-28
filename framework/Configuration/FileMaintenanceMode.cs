using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Configuration;

/// <summary>File-backed maintenance mode store under <c>storage/framework/down</c>.</summary>
public sealed class FileMaintenanceMode : IMaintenanceMode, ISingleServerOnly
{
    private readonly string filePath;

    public FileMaintenanceMode(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        filePath = Path.Combine(root, "storage", "framework", "down");
    }

    public string SingleServerReason => "FileMaintenanceMode stores maintenance mode state on one machine's local filesystem.";
    public string SingleServerFix => "Set MAINTENANCE_DRIVER=cache with a shared cache store, or register a shared IMaintenanceMode.";

    public ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (File.GetAttributes(filePath).HasFlag(FileAttributes.Directory))
                throw SettingsError.Of("The maintenance marker 'storage/framework/down'", "is a directory. Expected a file.");
            return ValueTask.FromResult(true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return ValueTask.FromResult(false);
        }
    }

    public async ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsActiveAsync(cancellationToken).ConfigureAwait(false))
            return null;
        try
        {
            var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
            return MaintenancePayloadCodec.Deserialize(bytes);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        payload.Validate();
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var bytes = MaintenancePayloadCodec.SerializeToUtf8Bytes(payload);
        FileProtection.WriteBytesOwnerOnly(filePath, bytes, overwrite: true, checkExisting: false);
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Delete(filePath);
        }
        catch (DirectoryNotFoundException)
        {
            // No maintenance marker has been written yet.
        }
        return Task.CompletedTask;
    }
}
