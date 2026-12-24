using ModelContextProtocol;
using System.Security.Claims;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>One protocol request, independent of the transport that carried it.</summary>
/// <param name="Server">The server that received it.</param>
/// <param name="Services">The service scope of this request.</param>
/// <param name="User">The caller.</param>
/// <param name="Scopes">The granted OAuth scopes, or null when scopes do not apply.</param>
/// <param name="ProtocolVersion">The negotiated protocol version.</param>
/// <param name="Progress">Sends progress when the client asked for it.</param>
/// <param name="OnServerError">Receives the exception behind a generic error, for tests.</param>
internal sealed record McpInvocation(
    McpServerDefinition Server,
    IServiceProvider Services,
    ClaimsPrincipal? User,
    IReadOnlySet<string>? Scopes,
    string? ProtocolVersion = null,
    Func<ProgressNotificationValue, CancellationToken, Task>? Progress = null,
    Action<Exception>? OnServerError = null)
{
    private static readonly Dictionary<string, string> NoVariables = [];

    public McpCatalog Catalog => Server.Catalog(Services);

    public McpRequest Request(IReadOnlyDictionary<string, string>? variables = null) =>
        new(Server.Name, User, Progress, variables ?? NoVariables);
}
