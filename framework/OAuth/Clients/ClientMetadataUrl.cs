namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Recognizes a client ID that is the URL of a metadata document.</summary>
internal static class ClientMetadataUrl
{
    private const int MaxLength = 1024;

    /// <summary>Requires a canonical HTTPS URL on a DNS name and the default port, with a path and without user info or a fragment.</summary>
    internal static bool IsValid(string? value) =>
        value is { Length: <= MaxLength }
        && value.StartsWith("https://", StringComparison.Ordinal)
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && string.Equals(uri.AbsoluteUri, value, StringComparison.Ordinal)
        && uri is { HostNameType: UriHostNameType.Dns, IsDefaultPort: true, UserInfo.Length: 0, AbsolutePath.Length: > 1 }
        && !value.Contains('#', StringComparison.Ordinal);
}
