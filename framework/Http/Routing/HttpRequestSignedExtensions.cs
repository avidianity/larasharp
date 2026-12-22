using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Http.Routing;

/// <summary>Signed URL validation extension methods on <see cref="HttpRequest"/>.</summary>
public static class HttpRequestSignedExtensions
{
    /// <summary>Determines whether <paramref name="request"/> carries a valid, unexpired signature.</summary>
    public static bool HasValidSignature(this HttpRequest request, bool absolute = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveGenerator(request).HasValidSignature(request, absolute);
    }

    /// <summary>Determines whether <paramref name="request"/> carries a valid, unexpired relative signature.</summary>
    public static bool HasValidRelativeSignature(this HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveGenerator(request).HasValidRelativeSignature(request);
    }

    /// <summary>Determines whether <paramref name="request"/> carries a valid absolute signature while ignoring <paramref name="ignoreQuery"/>.</summary>
    public static bool HasValidSignatureWhileIgnoring(this HttpRequest request, params string[] ignoreQuery)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveGenerator(request).HasValidSignature(request, absolute: true, ignoreQuery);
    }

    /// <summary>Determines whether <paramref name="request"/> carries a valid signature while ignoring <paramref name="ignoreQuery"/>.</summary>
    public static bool HasValidSignatureWhileIgnoring(
        this HttpRequest request,
        IEnumerable<string> ignoreQuery,
        bool absolute)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveGenerator(request).HasValidSignature(request, absolute, ignoreQuery);
    }

    /// <summary>Determines whether <paramref name="request"/> carries a valid relative signature while ignoring <paramref name="ignoreQuery"/>.</summary>
    public static bool HasValidRelativeSignatureWhileIgnoring(this HttpRequest request, params string[] ignoreQuery)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveGenerator(request).HasValidRelativeSignature(request, ignoreQuery);
    }

    private static ISignedUrlGenerator ResolveGenerator(HttpRequest request) =>
        request.HttpContext.RequestServices.GetRequiredService<ISignedUrlGenerator>();
}
