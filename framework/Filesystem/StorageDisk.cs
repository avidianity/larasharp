using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Filesystem;

public sealed class StorageDisk
{
    private const int MaxPathLength = 1024;
    private readonly IFilesystemDriver backend;
    private readonly Uri origin;
    private readonly FileLinkSigner signer;
    private readonly Func<DateTimeOffset> clock;
    private readonly string? pathPrefix;
    private readonly IsolationGuard? guard;
    private readonly IScopedApplication? host;

    public StorageDisk(IFilesystemDriver backend, Uri origin, ReadOnlySpan<byte> signingKey, Func<DateTimeOffset> clock)
        : this(backend, origin, signingKey, clock, pathPrefix: null)
    {
    }

    public StorageDisk(
        IFilesystemDriver backend,
        Uri origin,
        ReadOnlySpan<byte> signingKey,
        Func<DateTimeOffset> clock,
        string? pathPrefix)
        : this(backend, origin, signingKey, clock, pathPrefix, guard: null)
    {
    }

    internal StorageDisk(
        IFilesystemDriver backend,
        Uri origin,
        ReadOnlySpan<byte> signingKey,
        Func<DateTimeOffset> clock,
        string? pathPrefix,
        IsolationGuard? guard,
        IScopedApplication? host = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThan(signingKey.Length, 32);
        if (!origin.IsAbsoluteUri)
        {
            throw new ArgumentException("The file origin must be an absolute URI.", nameof(origin));
        }

        if (origin.Scheme != Uri.UriSchemeHttps || !origin.AbsolutePath.EndsWith('/', StringComparison.Ordinal) ||
            origin.Query.Length + origin.Fragment.Length + origin.UserInfo.Length != 0)
        {
            throw new ArgumentException("Use an HTTPS directory URL.", nameof(origin));
        }

        this.backend = backend;
        this.origin = origin;
        signer = new FileLinkSigner(signingKey.ToArray(), clock);
        this.clock = clock;
        this.pathPrefix = pathPrefix;
        this.guard = guard;
        this.host = host;
    }

    public static string GeneratePath(string directory) => Validate(Validate(directory) + "/" + Guid.NewGuid().ToString("N"));

    public Task PutAsync(string path, Stream content, Visibility visibility = Visibility.Private,
        CancellationToken cancellationToken = default)
    {
        var resolved = ResolvePath(path);
        return FilesystemTelemetry.RunAsync("put", backend.GetType().Name, async () =>
        {
            await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
            await backend.PutAsync(resolved, content, visibility, cancellationToken).ConfigureAwait(false);
            return true;
        });
    }

    public Task<Stream?> GetAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(Validate(path), false, cancellationToken);

    /// <summary>Returns the payload size in bytes, or null when the object is missing.</summary>
    public async Task<long?> SizeAsync(string path, CancellationToken cancellationToken = default)
    {
        var content = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        if (content is null)
            return null;
        await using (content.ConfigureAwait(false))
        {
            if (content.CanSeek)
                return content.Length;

            var buffer = new byte[16384];
            long size = 0;
            int count;
            while ((count = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
                size = checked(size + count);
            return size;
        }
    }

    /// <summary>Copies the payload and its visibility, returning false for a missing source.</summary>
    public async Task<bool> CopyAsync(string source, string destination, CancellationToken cancellationToken = default)
    {
        Validate(source);
        Validate(destination);
        if (source == destination)
            throw new ArgumentException("Choose a different destination.", nameof(destination));

        var result = await ReadWithVisibilityAsync(source, cancellationToken).ConfigureAwait(false);
        if (result is null)
            return false;

        var (content, visibility) = result.Value;
        await using (content.ConfigureAwait(false))
            await PutAsync(destination, content, visibility, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Copies then deletes. Callers must serialize concurrent writes to the source.</summary>
    public async Task<bool> MoveAsync(string source, string destination, CancellationToken cancellationToken = default) =>
        await CopyAsync(source, destination, cancellationToken).ConfigureAwait(false)
        && await DeleteAsync(source, cancellationToken).ConfigureAwait(false);

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        var resolved = ResolvePath(path);
        return FilesystemTelemetry.RunAsync("exists", backend.GetType().Name, async () =>
        {
            await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
            return await backend.ExistsAsync(resolved, cancellationToken).ConfigureAwait(false);
        });
    }

    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var resolved = ResolvePath(path);
        return FilesystemTelemetry.RunAsync("delete", backend.GetType().Name, async () =>
        {
            await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
            return await backend.DeleteAsync(resolved, cancellationToken).ConfigureAwait(false);
        });
    }

    /// <summary>Returns the address of a file. It contains the whole path of the backend, so a CDN or a public bucket can serve it.</summary>
    public Uri Url(string path) => PublicUrl(ResolvePath(path), signed: false);

    public Uri TemporaryUrl(string path, TimeSpan ttl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        var resolved = ResolvePath(path);
        return new Uri(PublicUrl(resolved, signed: true).AbsoluteUri + signer.CreateQuery(new Uri(origin, resolved), ttl));
    }

    public Uri DirectTemporaryUrl(string path, TimeSpan ttl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        var cleanPath = Validate(path);
        return backend.TemporaryUrl(ResolvePath(cleanPath), clock() + ttl) ?? TemporaryUrl(cleanPath, ttl);
    }

    public Task<Stream?> OpenUrlAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        guard?.EnsureCurrent();
        url = WithConfiguredHost(url);
        if (!url.IsAbsoluteUri || !url.AbsoluteUri.StartsWith(origin.AbsoluteUri, StringComparison.Ordinal) ||
            url.Fragment.Length != 0 || (url.Query.Length != 0 && !signer.IsValid(url)))
        {
            return Task.FromResult<Stream?>(null);
        }

        var resolved = url.AbsolutePath[origin.AbsolutePath.Length..];
        return Unresolve(resolved) is { } path && IsValidPath(path) && resolved.Length <= MaxPathLength
            ? ReadAsync(path, url.Query.Length == 0, cancellationToken)
            : Task.FromResult<Stream?>(null);
    }

    private Uri PublicUrl(string resolved, bool signed) => new(host?.ApplyToLink(origin, signed) ?? origin, resolved);

    /// <summary>A signature covers the configured host, so a URL opens on every host of its isolation scope.</summary>
    private Uri WithConfiguredHost(Uri url) =>
        host is not null && pathPrefix is not null && url.IsAbsoluteUri
            ? new UriBuilder(url) { Host = origin.Host, Port = origin.Port }.Uri
            : url;

    private Task<Stream?> ReadAsync(string path, bool publicOnly, CancellationToken token)
    {
        var resolved = ResolvePath(path);
        return FilesystemTelemetry.RunAsync("get", backend.GetType().Name, async () =>
        {
            await DriverLifecycle.InitializeAsync(backend, token).ConfigureAwait(false);
            return await backend.GetAsync(resolved, publicOnly, token).ConfigureAwait(false);
        });
    }

    private Task<(Stream Content, Visibility Visibility)?> ReadWithVisibilityAsync(string path, CancellationToken token)
    {
        var resolved = ResolvePath(path);
        return FilesystemTelemetry.RunAsync("get", backend.GetType().Name, async () =>
        {
            await DriverLifecycle.InitializeAsync(backend, token).ConfigureAwait(false);
            return await backend.GetWithVisibilityAsync(resolved, token).ConfigureAwait(false);
        });
    }

    private string ResolvePath(string path)
    {
        guard?.EnsureCurrent();
        var clean = Validate(path);
        var resolved = pathPrefix is null ? clean : $"{pathPrefix}/{clean}";
        return resolved.Length <= MaxPathLength
            ? resolved
            : throw new ArgumentException("Invalid storage path.", nameof(path));
    }

    private string? Unresolve(string resolved)
    {
        if (pathPrefix is null)
            return resolved;
        return resolved.StartsWith(pathPrefix + "/", StringComparison.Ordinal) ? resolved[(pathPrefix.Length + 1)..] : null;
    }

    private static bool IsValidPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length <= MaxPathLength && !path.Split('/').Any(InvalidSegment);

    private static string Validate(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!IsValidPath(path))
        {
            throw new ArgumentException("Invalid storage path.", nameof(path));
        }

        return path;
    }

    private static bool InvalidSegment(string segment) =>
        segment is "" or "." or ".." ||
        segment.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.'));
}
