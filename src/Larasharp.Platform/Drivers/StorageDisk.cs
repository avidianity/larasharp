using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Platform.Drivers;

public enum Visibility
{
    Private,
    Public,
}

public abstract class StorageBackend
{
    internal abstract Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken);
    internal abstract Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken);
    internal abstract Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);
    internal abstract Task<bool> DeleteAsync(string path, CancellationToken cancellationToken);
}

public sealed class StorageDisk
{
    private readonly StorageBackend backend;
    private readonly Uri origin;
    private readonly byte[] signingKey;
    private readonly Func<DateTimeOffset> clock;

    public StorageDisk(StorageBackend backend, Uri origin, ReadOnlySpan<byte> signingKey, Func<DateTimeOffset> clock)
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

    public Task PutAsync(string path, Stream content, Visibility visibility = Visibility.Private,
        CancellationToken cancellationToken = default) =>
        backend.PutAsync(Validate(path), content, visibility, cancellationToken);

    public Task<Stream?> GetAsync(string path, CancellationToken cancellationToken = default) =>
        backend.GetAsync(Validate(path), false, cancellationToken);

    public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) =>
        backend.ExistsAsync(Validate(path), cancellationToken);

    public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default) =>
        backend.DeleteAsync(Validate(path), cancellationToken);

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
        return backend.GetAsync(Validate(path), url.Query.Length == 0, cancellationToken);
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
