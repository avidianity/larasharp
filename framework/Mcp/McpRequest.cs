using Larasharp.Framework.Http.Exceptions;
using ModelContextProtocol;
using System.Globalization;
using System.Security.Claims;

namespace Larasharp.Framework.Mcp;

/// <summary>Describes the current call to a tool, resource, or prompt.</summary>
public sealed class McpRequest
{
    private readonly Func<ProgressNotificationValue, CancellationToken, Task>? progress;
    private readonly IReadOnlyDictionary<string, string> variables;

    internal McpRequest(
        string server,
        ClaimsPrincipal? user,
        Func<ProgressNotificationValue, CancellationToken, Task>? progress,
        IReadOnlyDictionary<string, string> variables)
    {
        Server = server;
        User = user;
        this.progress = progress;
        this.variables = variables;
    }

    /// <summary>Gets the name of the server that received the call.</summary>
    public string Server { get; }

    /// <summary>Gets the authenticated caller, or null for a guest.</summary>
    public ClaimsPrincipal? User { get; }

    /// <summary>Returns a decoded variable of the resource URI template. The value comes from the client, so check it.</summary>
    public string Variable(string name) =>
        variables.TryGetValue(name, out var value)
            ? value
            : throw new ArgumentException($"The resource URI template has no variable '{name}'.", nameof(name));

    /// <summary>
    /// Returns a variable of the resource URI template as a type such as <see cref="Guid"/>, <see cref="int"/> or a typed ID.
    /// A value that is not valid for the type answers "not found", because no resource has that address.
    /// </summary>
    public T Variable<T>(string name)
        where T : IParsable<T> =>
        T.TryParse(Variable(name), CultureInfo.InvariantCulture, out var value) ? value : throw HttpException.NotFound();

    /// <summary>Tells the client how far the call is. Does nothing when the client did not ask for progress.</summary>
    public Task ReportProgressAsync(
        double value,
        double? total = null,
        string? message = null,
        CancellationToken cancellationToken = default) =>
        progress is null
            ? Task.CompletedTask
            : progress(
                new ProgressNotificationValue { Progress = (float)value, Total = (float?)total, Message = message },
                cancellationToken);
}
