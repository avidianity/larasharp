using Larasharp.Framework.Http.Exceptions;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Controllers;

/// <summary>Base class for API controllers with request metadata and abort helpers.</summary>
[ApiController]
public abstract class Controller : ControllerBase
{
    /// <summary>The server-assigned UUID v7 request identifier.</summary>
    protected string RequestId => HttpContext.RequestId();

    /// <summary>The normalized remote client IP address, or null when unavailable.</summary>
    protected string? ClientIp => HttpContext.ClientIp();

    /// <summary>The bearer token from the <c>Authorization</c> header, or null when absent.</summary>
    protected string? BearerToken => HttpContext.BearerToken();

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
