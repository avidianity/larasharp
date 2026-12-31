using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Filesystem.Drivers;

public sealed class LocalStorage : IFilesystemDriver, ISingleServerOnly, IHealthCheck
{
    private readonly string root;
    private readonly bool shared;
    private readonly Lock gate = new();

    public LocalStorage(string directory, bool shared = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.shared = shared;
        var fullPath = Path.GetFullPath(directory);
        EnsureNoLinkAncestors(fullPath);
        root = Directory.CreateDirectory(fullPath).FullName;
        CheckRoot();
    }

    public bool IsSingleServerOnly => !shared;
    public string SingleServerReason => "LocalStorage writes files to one machine's local filesystem.";
    public string SingleServerFix => "Register a shared IFilesystemDriver, or set FILESYSTEM_SHARED=true if the storage directory is shared across servers.";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(RootAvailable() ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("The storage folder of the local disk is missing, or it is a link."));
    }

    private bool RootAvailable()
    {
        var directory = new DirectoryInfo(root);
        return directory.Exists && directory.LinkTarget is null && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private static void EnsureNoLinkAncestors(string fullPath)
    {
        for (var current = new DirectoryInfo(fullPath); current is not null; current = current.Parent)
        {
            if (IsSystemMacRootLink(current))
                continue;
            if (current.LinkTarget is not null || (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("The storage root must be a directory and cannot be a link.");
        }
        if (File.Exists(fullPath))
            throw new IOException("The storage root must be a directory and cannot be a link.");
    }

    private static bool IsSystemMacRootLink(DirectoryInfo directory) =>
        OperatingSystem.IsMacOS()
        && directory.Parent?.Parent is null
        && directory.LinkTarget is "private/var" or "private/tmp" or "private/etc";

    private void CheckRoot()
    {
        if (!RootAvailable())
        {
            throw new IOException("The storage root must be a directory and cannot be a link.");
        }
    }

    private string Resolve(string path)
    {
        CheckRoot();
        var file = Path.Join(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))));
        if (new FileInfo(file).LinkTarget != null)
        {
            throw new IOException("Storage files cannot be links.");
        }

        return file;
    }

    public async Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var target = Resolve(path);
        var temp = Path.Join(root, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            await using (stream.ConfigureAwait(false))
            {
                var header = new[] { visibility == Visibility.Public ? (byte)1 : (byte)0 };
                await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                await content.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
            }

            lock (gate)
            {
                Publish(temp, target);
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private void Publish(string temp, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.Move(temp, target, overwrite: true);
            return;
        }
        PublishWindows(temp, target);
    }

    internal void PublishWindows(string temp, string target)
    {
        // On Windows, move an open destination aside before renaming the replacement into place.
        var backup = Path.Join(root, Path.GetRandomFileName());
        var movedOld = false;
        try
        {
            File.Move(target, backup);
            movedOld = true;
        }
        catch (FileNotFoundException)
        {
            // Destination did not exist or was deleted concurrently.
        }

        try
        {
            File.Move(temp, target, overwrite: false);
        }
        catch
        {
            if (movedOld)
                TryRestore(backup, target);
            throw;
        }

        if (movedOld)
            TryDelete(backup);
    }

    private static void TryRestore(string backup, string target)
    {
        try
        {
            File.Move(backup, target, overwrite: false);
        }
        catch (IOException)
        {
            // Keep the original failure from publishing the replacement file.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Active Windows readers keep the renamed old file until closed.
        }
    }

    public async Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await OpenWithVisibilityAsync(Resolve(path), publicOnly, cancellationToken).ConfigureAwait(false);
        return result?.Content;
    }

    public Task<(Stream Content, Visibility Visibility)?> GetWithVisibilityAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return OpenWithVisibilityAsync(Resolve(path), publicOnly: false, cancellationToken);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the opened FileStream transfers to PayloadStream on success and is disposed asynchronously on all other paths.")]
    private static async Task<(Stream Content, Visibility Visibility)?> OpenWithVisibilityAsync(
        string file,
        bool publicOnly,
        CancellationToken cancellationToken)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, true);
            var header = new byte[1];
            if (await stream.ReadAsync(header, cancellationToken).ConfigureAwait(false) != 1)
                return null;

            var flag = header[0];
            if (flag != 1 && (flag != 0 || publicOnly))
                return null;

            var visibility = flag == 1 ? Visibility.Public : Visibility.Private;
            var payload = new PayloadStream(stream);
            stream = null;
            return (payload, visibility);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        finally
        {
            if (stream is not null)
                await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(Resolve(path)));
    }

    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = Resolve(path);
        var temp = Path.Join(root, Path.GetRandomFileName());
        lock (gate)
        {
            try
            {
                File.Move(file, temp);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return Task.FromResult(false);
            }
        }

        if (OperatingSystem.IsWindows())
            TryDelete(temp);
        else
            File.Delete(temp);
        return Task.FromResult(true);
    }
}
