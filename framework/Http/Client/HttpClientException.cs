using System.Globalization;
using System.Net;

namespace Larasharp.Framework.Http.Client;

/// <summary>Thrown when an outbound HTTP request returns a failure status code and <see cref="HttpClientResponse.Throw()"/> is invoked.</summary>
public sealed class HttpClientException : Exception
{
    public HttpClientException()
        : this(HttpClientResponse.Empty)
    {
    }

    public HttpClientException(string message)
        : base(message)
    {
        Response = HttpClientResponse.Empty;
    }

    public HttpClientException(string message, Exception innerException)
        : base(message, innerException)
    {
        Response = HttpClientResponse.Empty;
    }

    public HttpClientException(HttpClientResponse response, Exception? innerException = null)
        : base(FormatMessage(response), innerException)
    {
        Response = response;
    }

    /// <summary>The buffered HTTP response that triggered this exception.</summary>
    public HttpClientResponse Response { get; }

    /// <summary>The numeric HTTP status code.</summary>
    public int Status => Response.Status;

    /// <summary>The HTTP status code.</summary>
    public HttpStatusCode StatusCode => Response.StatusCode;

    private static string FormatMessage(HttpClientResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var method = response.RequestMethod?.Method ?? "REQUEST";
        var url = response.RequestUri?.AbsoluteUri ?? response.RequestUri?.ToString() ?? "(unknown)";
        return string.Create(CultureInfo.InvariantCulture, $"HTTP {response.Status} returned from {method} {url}");
    }
}
