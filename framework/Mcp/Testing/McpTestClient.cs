using Larasharp.Framework.Mcp.Server;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;

namespace Larasharp.Framework.Mcp.Testing;

/// <summary>Calls one MCP server in process. Each call gets its own service scope, like a real request.</summary>
public sealed class McpTestClient
{
    private readonly IServiceProvider services;
    private readonly McpServerDefinition server;
    private readonly ClaimsPrincipal? user;
    private readonly IReadOnlySet<string>? scopes;

    internal McpTestClient(IServiceProvider services, McpServerDefinition server, ClaimsPrincipal? user, IReadOnlySet<string>? scopes)
    {
        this.services = services;
        this.server = server;
        this.user = user;
        this.scopes = scopes;
    }

    /// <summary>Returns a client whose calls act as this user.</summary>
    public McpTestClient ActingAs(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return new(services, server, principal, scopes);
    }

    /// <summary>Returns a client whose calls act as a user with this identifier and these roles.</summary>
    public McpTestClient ActingAs(string userId, params string[] roles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(roles);
        var claims = roles.Select(role => new Claim(ClaimTypes.Role, role)).Prepend(new Claim(ClaimTypes.NameIdentifier, userId));
        return ActingAs(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")));
    }

    /// <summary>Returns a client whose token grants exactly these scopes. Without it, the token of an OAuth server grants none.</summary>
    public McpTestClient WithScopes(params string[] granted) =>
        new(services, server, user, granted.ToHashSet(StringComparer.Ordinal));

    /// <summary>Calls a tool with a JSON object of arguments.</summary>
    public Task<McpTestResult> CallToolAsync(
        string name, [StringSyntax(StringSyntaxAttribute.Json)] string arguments = "{}", CancellationToken cancellationToken = default) => CallAsync(
        call => McpToolCalls.CallAsync(call, new CallToolRequestParams { Name = name, Arguments = Parse(arguments) }, cancellationToken),
        (result, cause) => new McpTestResult(result.Content, result.IsError == true, result.StructuredContent, cause),
        cancellationToken);

    /// <summary>Reads a resource.</summary>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "The protocol compares resource URIs as text.")]
    public Task<McpTestResult> ReadResourceAsync(string uri, CancellationToken cancellationToken = default) => CallAsync(
        call => McpResourceCalls.ReadAsync(call, new ReadResourceRequestParams { Uri = uri }, cancellationToken),
        (result, _) => new McpTestResult(result.Contents.Select(content => new EmbeddedResourceBlock { Resource = content }), false, null),
        cancellationToken);

    /// <summary>Gets a prompt with a JSON object of string arguments.</summary>
    public Task<McpTestResult> GetPromptAsync(
        string name, [StringSyntax(StringSyntaxAttribute.Json)] string arguments = "{}", CancellationToken cancellationToken = default) => CallAsync(
        call => McpPromptCalls.GetAsync(call, new GetPromptRequestParams { Name = name, Arguments = Parse(arguments) }, cancellationToken),
        (result, _) => new McpTestResult(result.Messages.Select(message => message.Content), false, null),
        cancellationToken);

    /// <summary>Lists the first page of tools the user may see.</summary>
    public async Task<IReadOnlyList<Tool>> ListToolsAsync(CancellationToken cancellationToken = default) =>
        [.. (await ListAsync(call => McpListCalls.ToolsAsync(call, null, cancellationToken), cancellationToken).ConfigureAwait(false)).Tools];

    /// <summary>Lists the first page of resources the user may see.</summary>
    public async Task<IReadOnlyList<Resource>> ListResourcesAsync(CancellationToken cancellationToken = default) =>
        [.. (await ListAsync(call => McpListCalls.ResourcesAsync(call, null, cancellationToken), cancellationToken).ConfigureAwait(false)).Resources];

    /// <summary>Lists the first page of prompts the user may see.</summary>
    public async Task<IReadOnlyList<Prompt>> ListPromptsAsync(CancellationToken cancellationToken = default) =>
        [.. (await ListAsync(call => McpListCalls.PromptsAsync(call, null, cancellationToken), cancellationToken).ConfigureAwait(false)).Prompts];

    private async Task<McpTestResult> CallAsync<T>(
        Func<McpInvocation, Task<T>> action, Func<T, Exception?, McpTestResult> build, CancellationToken cancellationToken)
    {
        Exception? cause = null;
        try
        {
            var result = await RunAsync(action, error => cause = error, cancellationToken).ConfigureAwait(false);
            return build(result, cause);
        }
        catch (McpProtocolException error)
        {
            return McpTestResult.Refused(error, cause);
        }
    }

    private async Task<T> ListAsync<T>(Func<McpInvocation, Task<T>> action, CancellationToken cancellationToken)
    {
        Exception? cause = null;
        try
        {
            return await RunAsync(action, error => cause = error, cancellationToken).ConfigureAwait(false);
        }
        catch (McpProtocolException error)
        {
            throw cause is null
                ? new McpAssertionException(error.Message, error)
                : new McpAssertionException($"{error.Message}. Cause: {cause.Message}", cause);
        }
    }

    private Task<T> RunAsync<T>(Func<McpInvocation, Task<T>> action, Action<Exception> onServerError, CancellationToken cancellationToken)
    {
        // Over HTTP the same token gets a 403 before the request reaches the server.
        if (scopes is not null && server.OAuth is { RequiredScopes: var required } && !required.All(scopes.Contains))
            throw new McpProtocolException(
                $"The token does not have the scopes this server requires. Call WithScopes({string.Join(", ", required.Select(scope => $"\"{scope}\""))}).",
                McpErrorCode.InvalidRequest);
        return new McpOwnedScope(services, (_, _) => Task.FromResult(user), scopes)
            .RunAsync((scope, caller, granted) => action(new McpInvocation(server, scope, caller, granted, OnServerError: onServerError)), cancellationToken);
    }

    private static Dictionary<string, JsonElement> Parse(string arguments)
    {
        using var document = JsonDocument.Parse(arguments);
        return document.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal);
    }
}
