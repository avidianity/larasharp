using Larasharp.Framework.Foundation.Contracts;
using Microsoft.AspNetCore.Http.Features;

namespace Larasharp.Framework.Tenancy.Middleware;

/// <summary>Runs every response callback in the tenant that registered it, because the server calls it outside of the request's flow.</summary>
internal sealed class TenantResponse(IHttpResponseFeature response, IIsolationScope isolation) : IHttpResponseFeature
{
    public int StatusCode
    {
        get => response.StatusCode;
        set => response.StatusCode = value;
    }

    public string? ReasonPhrase
    {
        get => response.ReasonPhrase;
        set => response.ReasonPhrase = value;
    }

    public IHeaderDictionary Headers
    {
        get => response.Headers;
        set => response.Headers = value;
    }

    [Obsolete("Use IHttpResponseBodyFeature instead.")]
    public Stream Body
    {
        get => response.Body;
        set => response.Body = value;
    }

    public bool HasStarted => response.HasStarted;

    public void OnStarting(Func<object, Task> callback, object state) => response.OnStarting(InTenant(callback), state);

    public void OnCompleted(Func<object, Task> callback, object state) => response.OnCompleted(InTenant(callback), state);

    private Func<object, Task> InTenant(Func<object, Task> callback)
    {
        var run = isolation.Capture();
        return state => run(() => callback(state));
    }
}
