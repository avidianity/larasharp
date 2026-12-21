using Larasharp.Framework.Http.Client;

namespace Larasharp.Framework.Testing;

/// <summary>Thrown when a fluent <see cref="TestResponse"/> assertion fails.</summary>
public sealed class TestAssertionException : Exception
{
    public TestAssertionException()
        : this("HTTP test assertion failed.", response: null)
    {
    }

    public TestAssertionException(string message)
        : this(message, response: null)
    {
    }

    public TestAssertionException(string message, Exception innerException)
        : base(message, innerException)
    {
        Response = null;
    }

    public TestAssertionException(string message, HttpClientResponse? response)
        : base(message)
    {
        Response = response;
    }

    /// <summary>The response associated with the failed assertion, if available.</summary>
    public HttpClientResponse? Response { get; }
}
