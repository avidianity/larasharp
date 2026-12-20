using Larasharp.Framework.Filesystem.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Filesystem.Drivers;

public sealed class LocalStorage : IFilesystemDriver, IHealthCheck
{
    private readonly string root;
    private readonly Lock gate = new();

    public LocalStorage(string directory)
    {
        root = Directory.CreateDirectory(directory).FullName;
        CheckRoot();
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(RootAvailable() ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy());
    }

    private bool RootAvailable()
    {
        var directory = new DirectoryInfo(root);
        return directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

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
                stream.WriteByte(visibility == Visibility.Public ? (byte)1 : (byte)0);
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

    private static void Publish(string temp, string target)
    {
        // Windows cannot move over an open destination, even when readers share delete access.
        if (OperatingSystem.IsWindows() && File.Exists(target))
        {
            try
            {
                File.Replace(temp, target, null);
                return;
            }
            catch (FileNotFoundException) when (File.Exists(temp))
            {
                // A concurrent delete removed the destination before replacement.
            }
        }

        File.Move(temp, target, true);
    }

    public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<Stream?>(Open(Resolve(path), publicOnly));
    }

    private static PayloadStream? Open(string file, bool publicOnly)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, true);
            var flag = stream.ReadByte();
            if (flag != 1 && (flag != 0 || publicOnly))
                return null;

            var payload = new PayloadStream(stream);
            stream = null;
            return payload;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        finally
        {
            stream?.Dispose();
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

        File.Delete(temp);
        return Task.FromResult(true);
    }
}
