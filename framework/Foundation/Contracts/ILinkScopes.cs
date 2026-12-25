namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Reads the isolation scope from links that a package created, so a host that all scopes share can serve them.</summary>
internal interface ILinkScopes
{
    /// <summary>Returns the scope that the address of a request names, or null for every other address and for a changed or expired link.</summary>
    string? Find(HttpRequest request);
}
