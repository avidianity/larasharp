using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Represents an exception carrying an HTTP status code and optional response headers.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Contract intentionally implemented by HTTP exception types.")]
public interface IHttpException
{
    /// <summary>Gets the HTTP status code.</summary>
    int StatusCode { get; }

    /// <summary>Gets optional response headers to attach to the error response.</summary>
    IReadOnlyDictionary<string, string>? Headers { get; }
}
