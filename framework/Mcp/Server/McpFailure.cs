using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using ModelContextProtocol;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Turns an exception into a message that is safe to send, and reports the ones the application must know about.</summary>
/// <param name="Status">The HTTP status the exception maps to.</param>
/// <param name="Message">The message for the client.</param>
internal sealed record McpFailure(int Status, string Message)
{
    public bool IsServerError => Status >= StatusCodes.Status500InternalServerError;

    public McpProtocolException ToProtocol() => new(Message, IsServerError ? McpErrorCode.InternalError : McpErrorCode.InvalidParams);

    /// <summary>Tells whether an exception refuses the caller, unlike one that means the application failed.</summary>
    public static bool IsRefusal(Exception exception, McpInvocation call) =>
        exception is not McpException && Translate(exception, call).Status < StatusCodes.Status500InternalServerError;

    public static async Task<McpFailure> FromAsync(Exception exception, McpInvocation call, string? primitive, CancellationToken cancellationToken)
    {
        var messages = call.Services.GetRequiredService<MessageCatalog>();
        var handler = call.Services.GetService<IApplicationExceptionHandler>();
        var error = Translate(exception, call);
        if (error.Status < StatusCodes.Status500InternalServerError)
            return new McpFailure(error.Status, Describe(error, messages));

        call.OnServerError?.Invoke(exception);
        if (handler is not null)
        {
            var context = new Dictionary<string, object?>(StringComparer.Ordinal) { ["mcp.server"] = call.Server.Name, ["mcp.primitive"] = primitive };
            await handler.ReportAsync(exception, context, cancellationToken).ConfigureAwait(false);
        }

        return new McpFailure(error.Status, messages.Get(error.MessageKey));
    }

    private static HttpException Translate(Exception exception, McpInvocation call) => ErrorTranslation.Translate(
        exception, call.Services.GetRequiredService<MessageCatalog>(), call.Services.GetService<IApplicationExceptionHandler>());

    private static string Describe(HttpException error, MessageCatalog messages)
    {
        var summary = error.UserMessage ?? messages.Get(error.MessageKey);
        return string.Join('\n', error.Errors
            .SelectMany(field => field.Value.Select(message => $"{field.Key}: {message}"))
            .Prepend(summary));
    }
}
