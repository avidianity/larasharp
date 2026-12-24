namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Endpoint metadata that answers clients which need more than an HTTP status when their isolation scope is not served.</summary>
internal interface IScopeRefusal
{
    /// <summary>Answers the request, or returns <c>false</c> when the normal HTTP status is right for it.</summary>
    Task<bool> TryRefuseAsync(HttpContext context, ScopeState state);
}
