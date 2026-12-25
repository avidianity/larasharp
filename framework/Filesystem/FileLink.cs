using Larasharp.Framework.Foundation;

namespace Larasharp.Framework.Filesystem;

/// <summary>What the address of a request says about a file of an isolation scope. Nothing is checked yet, and reading it needs no secret.</summary>
/// <param name="Address">The address with the configured host, which the signature covers.</param>
/// <param name="Disk">The name of the disk, or null for the default one.</param>
/// <param name="Scope">The isolation scope that owns the file.</param>
internal sealed record FileLink(Uri Address, string? Disk, string Scope)
{
    internal static FileLink? Read(HttpRequest request, Uri origin)
    {
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            return null;
        if (AddressOf(request, origin) is not { } address || !address.AbsoluteUri.StartsWith(origin.AbsoluteUri, StringComparison.Ordinal))
            return null;

        var path = address.AbsolutePath[origin.AbsolutePath.Length..];
        if (IsolationKey.ScopeOfPath(path) is { } scope)
            return new FileLink(address, Disk: null, scope);

        return path.Split('/', 2) is [['~', .. var disk], var rest] && IsolationKey.ScopeOfPath(rest) is { } owner
            ? new FileLink(address, Uri.UnescapeDataString(disk), owner)
            : null;
    }

    /// <summary>Returns the address of a request with the configured host, or null when it is not a valid address.</summary>
    internal static Uri? AddressOf(HttpRequest request, Uri origin) =>
        Uri.TryCreate(
            origin.GetLeftPart(UriPartial.Authority)
                + request.PathBase.ToUriComponent()
                + request.Path.ToUriComponent()
                + request.QueryString.ToUriComponent(),
            UriKind.Absolute,
            out var address) ? address : null;
}
