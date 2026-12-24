using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>Refuses a request with a <c>WWW-Authenticate</c> challenge that tells the client how to get a token.</summary>
[DontReport]
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Applications catch it as IHttpException.")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A challenge always has a status and a header.")]
internal sealed class McpChallengeException(int status, string message, string challenge) : Exception(message), IHttpException
{
    public int StatusCode => status;

    public IReadOnlyDictionary<string, string>? Headers { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal) { ["WWW-Authenticate"] = challenge };
}
