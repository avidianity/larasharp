namespace Larasharp.Framework.OAuth;

/// <summary>An API that access tokens can be issued for. Its canonical URI is the token audience.</summary>
/// <param name="Identifier">The canonical resource URI.</param>
/// <param name="IsLocal">Whether this application serves the resource, so the <c>oauth</c> guard accepts its tokens.</param>
/// <param name="MetadataUrl">The protected resource metadata URL advertised in challenges, when the resource publishes one.</param>
public sealed record OAuthResource(string Identifier, bool IsLocal, Uri? MetadataUrl = null)
{
    internal string Path { get; } = PathOf(Identifier);

    /// <summary>Decodes the path of a URL in the way that ASP.NET Core decodes request paths, so the two can be compared.</summary>
    internal static string PathOf(string url) => PathString.FromUriComponent(new Uri(url)).Value!.TrimEnd('/');

    /// <summary>Writes a decoded path as a route pattern that matches only that path.</summary>
    internal static string RouteOf(string path) =>
        path.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

    internal bool Covers(string path) =>
        path.StartsWith(Path, StringComparison.OrdinalIgnoreCase)
        && (path.Length == Path.Length || path[Path.Length] == '/');

    /// <summary>Normalizes scheme and host case and drops a trailing slash, or returns null for an invalid resource URI.</summary>
    internal static string? Canonicalize(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !WebAddress.IsSecure(uri)
            || uri.UserInfo.Length > 0
            || value.Contains('#', StringComparison.Ordinal))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + uri.Query;
    }
}
