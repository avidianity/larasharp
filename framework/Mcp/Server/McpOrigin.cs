namespace Larasharp.Framework.Mcp.Server;

/// <summary>Normalizes web origins such as <c>https://app.example.com</c>.</summary>
internal static class McpOrigin
{
    public static string Parse(string origin) =>
        TryParse(origin) ?? throw new ArgumentException($"'{origin}' is not a web origin such as https://app.example.com.", nameof(origin));

    /// <summary>Returns the normalized origin, or null for anything else, including the opaque origin <c>null</c>.</summary>
    public static string? TryParse(string? origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.UserInfo.Length == 0
        && uri.Host.Length > 0
        && uri.PathAndQuery == "/"
        && uri.Fragment.Length == 0
            ? Of(uri)
            : null;

    public static string Of(Uri uri) => uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
}
