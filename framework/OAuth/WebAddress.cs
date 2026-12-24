namespace Larasharp.Framework.OAuth;

internal static class WebAddress
{
    /// <summary>Accepts HTTPS anywhere and plain HTTP only on the loopback interface.</summary>
    internal static bool IsSecure(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

    /// <summary>Adds query parameters to a URL without rewriting the part that was already there.</summary>
    internal static string AddQuery(string url, params ReadOnlySpan<(string Name, string? Value)> parameters)
    {
        var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var builder = new System.Text.StringBuilder(url);
        foreach (var (name, value) in parameters)
        {
            if (value is null)
                continue;
            builder.Append(separator).Append(name).Append('=').Append(Uri.EscapeDataString(value));
            separator = '&';
        }

        return builder.ToString();
    }
}
