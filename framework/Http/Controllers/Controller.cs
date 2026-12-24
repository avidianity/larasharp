using Larasharp.Framework.Authorization;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Controllers;

/// <summary>Base class for API controllers with request metadata, gate authorization, and abort helpers.</summary>
[ApiController]
public abstract class Controller : ControllerBase
{
    /// <summary>The scoped <see cref="IGate"/> for the current HTTP request.</summary>
    protected IGate Gate => HttpContext.RequestServices.GetRequiredService<IGate>();

    /// <summary>The server-assigned UUID v7 request identifier.</summary>
    protected string RequestId => HttpContext.RequestId();

    /// <summary>The normalized remote client IP address, or null when unavailable.</summary>
    protected string? ClientIp => HttpContext.ClientIp();

    /// <summary>The bearer token from the <c>Authorization</c> header, or null when absent.</summary>
    protected string? BearerToken => HttpContext.BearerToken();

    /// <summary>The request-scoped <see cref="ICookieJar"/>.</summary>
    protected ICookieJar Cookies => HttpContext.Cookies();

    /// <summary>Returns the request cookie value for <paramref name="name"/>, or null when absent.</summary>
    protected string? Cookie(string name) => HttpContext.Cookie(name);

    /// <summary>Returns true when the request contains a cookie with the given <paramref name="name"/>.</summary>
    protected bool HasCookie(string name) => HttpContext.HasCookie(name);

    /// <summary>Queues an existing cookie for the outgoing response.</summary>
    protected void QueueCookie(HttpCookie cookie) => HttpContext.QueueCookie(cookie);

    /// <summary>Creates and queues a cookie for the outgoing response.</summary>
    protected void QueueCookie(
        string name,
        string value,
        TimeSpan? lifetime = null,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null) =>
        HttpContext.QueueCookie(name, value, lifetime, path, domain, secure, httpOnly, sameSite);

    /// <summary>Queues an expiring cookie to remove <paramref name="name"/> from the client.</summary>
    protected void ForgetCookie(string name, string? path = null, string? domain = null) =>
        HttpContext.ForgetCookie(name, path, domain);

    /// <summary>Authorizes a resource-less ability through <see cref="Gate"/> or throws <see cref="AuthorizationException"/>.</summary>
    protected ValueTask<AuthorizationResponse> AuthorizeAsync(string ability, CancellationToken cancellationToken = default) =>
        Gate.AuthorizeAsync(ability, cancellationToken);

    /// <summary>Authorizes a resource instance ability through <see cref="Gate"/> or throws <see cref="AuthorizationException"/>.</summary>
    protected ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, T resource, CancellationToken cancellationToken = default)
        where T : notnull =>
        Gate.AuthorizeAsync(ability, resource, cancellationToken);

    /// <summary>Authorizes a class-level resource policy ability through <see cref="Gate"/> or throws <see cref="AuthorizationException"/>.</summary>
    protected ValueTask<AuthorizationResponse> AuthorizeAsync<T>(string ability, CancellationToken cancellationToken = default)
        where T : notnull =>
        Gate.AuthorizeAsync<T>(ability, cancellationToken);

    /// <summary>Throws <paramref name="exception"/> when <paramref name="condition"/> is true.</summary>
    protected static void AbortIf([DoesNotReturnIf(true)] bool condition, HttpException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (condition)
            throw exception;
    }

    /// <summary>Throws an <see cref="HttpException"/> for <paramref name="status"/> when <paramref name="condition"/> is true.</summary>
    protected static void AbortIf([DoesNotReturnIf(true)] bool condition, int status)
    {
        if (condition)
            throw HttpException.FromStatus(status);
    }

    /// <summary>Throws <paramref name="exception"/> when <paramref name="condition"/> is false.</summary>
    protected static void AbortUnless([DoesNotReturnIf(false)] bool condition, HttpException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (!condition)
            throw exception;
    }

    /// <summary>Throws an <see cref="HttpException"/> for <paramref name="status"/> when <paramref name="condition"/> is false.</summary>
    protected static void AbortUnless([DoesNotReturnIf(false)] bool condition, int status)
    {
        if (!condition)
            throw HttpException.FromStatus(status);
    }
}
