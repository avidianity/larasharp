using Larasharp.Framework.Support;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Contracts;

/// <summary>Generates and validates HMAC-SHA256 signed URLs and temporary expiring URLs.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Signed URL APIs accept string URLs alongside Uri and Url overloads.")]
[SuppressMessage("Design", "CA1055:URI-like return values should not be strings", Justification = "Signed URL generators return formatted URL strings ready for links and redirects.")]
public interface ISignedUrlGenerator
{
    /// <summary>Returns a signed copy of <paramref name="url"/>.</summary>
    string Sign(string url, bool absolute = true);

    /// <summary>Returns a signed copy of <paramref name="uri"/>.</summary>
    string Sign(Uri uri, bool absolute = true);

    /// <summary>Returns a signed copy of <paramref name="url"/>.</summary>
    string Sign(Url url, bool absolute = true);

    /// <summary>Returns a signed copy of <paramref name="url"/> that expires at <paramref name="expiresAt"/>.</summary>
    string TemporarySign(string url, DateTimeOffset expiresAt, bool absolute = true);

    /// <summary>Returns a signed copy of <paramref name="url"/> that expires after <paramref name="lifetime"/>.</summary>
    string TemporarySign(string url, TimeSpan lifetime, bool absolute = true);

    /// <summary>Determines whether <paramref name="url"/> carries a valid, unexpired signature.</summary>
    bool HasValidSignature(string url, bool absolute = true, IEnumerable<string>? ignoreQuery = null);

    /// <summary>Determines whether <paramref name="request"/> carries a valid, unexpired signature.</summary>
    bool HasValidSignature(HttpRequest request, bool absolute = true, IEnumerable<string>? ignoreQuery = null);

    /// <summary>Determines whether <paramref name="request"/> carries a valid, unexpired relative signature.</summary>
    bool HasValidRelativeSignature(HttpRequest request, IEnumerable<string>? ignoreQuery = null);
}
