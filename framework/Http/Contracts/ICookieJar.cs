namespace Larasharp.Framework.Http.Contracts;

/// <summary>Request-scoped cookie factory and queue for outgoing HTTP responses.</summary>
public interface ICookieJar
{
    /// <summary>Creates a new cookie using configured defaults for any omitted attributes.</summary>
    HttpCookie Make(
        string name,
        string value,
        TimeSpan? lifetime = null,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null);

    /// <summary>Creates a cookie that persists for 400 days.</summary>
    HttpCookie Forever(
        string name,
        string value,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null);

    /// <summary>Creates an expired cookie that instructs the client to delete it.</summary>
    HttpCookie Forget(string name, string? path = null, string? domain = null);

    /// <summary>Queues an existing cookie to be attached when the response starts.</summary>
    void Queue(HttpCookie cookie);

    /// <summary>Creates and queues a cookie to be attached when the response starts.</summary>
    void Queue(
        string name,
        string value,
        TimeSpan? lifetime = null,
        string? path = null,
        string? domain = null,
        bool? secure = null,
        bool? httpOnly = null,
        SameSiteMode? sameSite = null);

    /// <summary>Queues an expired cookie to delete it when the response starts.</summary>
    void Expire(string name, string? path = null, string? domain = null);

    /// <summary>Removes a queued cookie by name, or by name and path when specified.</summary>
    void Unqueue(string name, string? path = null);

    /// <summary>Returns true when a cookie with the given name (and optional path) is queued.</summary>
    bool HasQueued(string name, string? path = null);

    /// <summary>Returns the queued cookie for the given name (and optional path), or null if none is queued.</summary>
    HttpCookie? Queued(string name, string? path = null);

    /// <summary>Returns all cookies currently queued for the outgoing response.</summary>
    IReadOnlyList<HttpCookie> GetQueuedCookies();
}
