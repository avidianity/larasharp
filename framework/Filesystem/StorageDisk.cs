using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Filesystem;

public sealed class StorageDisk
{
    private readonly IFilesystemDriver backend;
    private readonly Uri origin;
    private readonly byte[] signingKey;
    private readonly Func<DateTimeOffset> clock;

    public StorageDisk(IFilesystemDriver backend, Uri origin, ReadOnlySpan<byte> signingKey, Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentOutOfRangeException.ThrowIfLessThan(signingKey.Length, 32);
        if (origin.Scheme != Uri.UriSchemeHttps || !origin.AbsolutePath.EndsWith('/', StringComparison.Ordinal) ||
            origin.Query.Length + origin.Fragment.Length + origin.UserInfo.Length != 0)
        {
            throw new ArgumentException("Use an HTTPS directory URL.", nameof(origin));
        }

        this.backend = backend;
        this.origin = origin;
        this.signingKey = signingKey.ToArray();
        this.clock = clock;
    }

    public static string GeneratePath(string directory) => Validate(Validate(directory) + "/" + Guid.NewGuid().ToString("N"));

    public async Task PutAsync(string path, Stream content, Visibility visibility = Visibility.Private,
        CancellationToken cancellationToken = default)
    {
        Validate(path);
        await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
        await backend.PutAsync(path, content, visibility, cancellationToken).ConfigureAwait(false);
    }

    public Task<Stream?> GetAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(Validate(path), false, cancellationToken);

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        Validate(path);
        await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
        return await backend.ExistsAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        Validate(path);
        await DriverLifecycle.InitializeAsync(backend, cancellationToken).ConfigureAwait(false);
        return await backend.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public Uri Url(string path) => new(origin, Validate(path));

    public Uri TemporaryUrl(string path, TimeSpan ttl)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1));
        var deadline = (clock() + ttl).ToUnixTimeMilliseconds();
        var resource = Url(path).AbsoluteUri + "?expires=" + deadline.ToString(CultureInfo.InvariantCulture);
        return new Uri(resource + "&signature=" + Convert.ToHexString(Sign(resource)));
    }

    public Task<Stream?> OpenUrlAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || !url.AbsoluteUri.StartsWith(origin.AbsoluteUri, StringComparison.Ordinal) ||
            url.Fragment.Length != 0 || (url.Query.Length != 0 && !ValidSignature(url)))
        {
            return Task.FromResult<Stream?>(null);
        }

        var path = url.AbsolutePath[origin.AbsolutePath.Length..];
        return ReadAsync(Validate(path), url.Query.Length == 0, cancellationToken);
    }

    private async Task<Stream?> ReadAsync(string path, bool publicOnly, CancellationToken token)
    {
        await DriverLifecycle.InitializeAsync(backend, token).ConfigureAwait(false);
        return await backend.GetAsync(path, publicOnly, token).ConfigureAwait(false);
    }

    private bool ValidSignature(Uri url)
    {
        var parts = url.Query.Split("&signature=", StringSplitOptions.None);
        if (parts.Length != 2 || !parts[0].StartsWith("?expires=", StringComparison.Ordinal) ||
            !long.TryParse(parts[0].AsSpan(9), NumberStyles.Integer, CultureInfo.InvariantCulture, out var deadline) ||
            deadline <= clock().ToUnixTimeMilliseconds())
        {
            return false;
        }

        var expected = Convert.ToHexString(Sign(url.GetLeftPart(UriPartial.Path) + parts[0]));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts[1]));
    }

    private byte[] Sign(string resource) => HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(resource));

    private static string Validate(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Length > 1024 || path.Split('/').Any(InvalidSegment))
        {
            throw new ArgumentException("Invalid storage path.", nameof(path));
        }

        return path;
    }

    private static bool InvalidSegment(string segment) =>
        segment is "" or "." or ".." ||
        segment.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.'));
}
