namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Reads the isolation scope from links that a package created, so a host that all scopes share can serve them.</summary>
internal interface ILinkScopes
{
    /// <summary>Returns whether the address of a request has the form of such a link, which no address of the application has.</summary>
    /// <param name="request">The request.</param>
    /// <param name="scope">The scope that the link names, or null for a broken, changed or expired link.</param>
    bool TryFind(HttpRequest request, out string? scope);
}
