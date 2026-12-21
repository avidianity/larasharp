using Larasharp.Framework.Http.ContentNegotiation;
using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>The one place that writes error responses, for exceptions and for empty error statuses.</summary>
internal sealed class ErrorRenderer(
    MessageCatalog messages,
    ErrorReporter reporter,
    IHostEnvironment environment,
    IOptions<JsonOptions> json) : IExceptionHandler
{
    public const string SummaryOneKey = "http-validation.SummaryOne";
    public const string SummaryManyKey = "http-validation.SummaryMany";

    /// <inheritdoc/>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            return false;
        }

        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            httpContext.Response.StatusCode = 499;
            return true;
        }

        await WriteAsync(httpContext, exception).ConfigureAwait(false);
        return true;
    }

    /// <summary>Renders an exception as an error response and reports it.</summary>
    public Task WriteAsync(HttpContext context, Exception exception)
    {
        var error = ErrorTranslation.Translate(exception, messages);
        reporter.Report(context, error);
        foreach (var (name, value) in error.Headers)
        {
            context.Response.Headers[name] = value;
        }

        var body = new ErrorBody(Message(error), error.Code, context.TraceIdentifier)
        {
            Errors = error.Errors.Count > 0 ? error.Errors : null,
        };
        return WriteBodyAsync(context, error.Status, error.Status >= 500 ? WithDetails(body, error) : body);
    }

    /// <summary>Writes the standard body for an error status that has no body yet, such as an unknown route.</summary>
    public Task WriteStatusAsync(HttpContext context)
    {
        if (context.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        var status = context.Response.StatusCode;
        reporter.ReportStatus(status);
        var code = ErrorCodes.ForStatus(status);
        return WriteBodyAsync(context, status, new ErrorBody(messages.Get(ErrorCodes.MessageKey(code)), code, context.TraceIdentifier));
    }

    private string Message(HttpException error)
    {
        var all = error.Errors.Values.SelectMany(list => list ?? []).ToList();
        if (all.Count == 0)
        {
            return error.UserMessage ?? messages.Get(error.MessageKey);
        }

        var first = all[0];
        var more = all.Count - 1;
        return more switch
        {
            0 => first,
            1 => messages.Format(SummaryOneKey, ("Message", first), ("Count", more)),
            _ => messages.Format(SummaryManyKey, ("Message", first), ("Count", more)),
        };
    }

    private ErrorBody WithDetails(ErrorBody body, HttpException error)
    {
        if (!environment.IsDevelopment())
        {
            return body;
        }

        var cause = error.InnerException ?? error;
        var frame = new StackTrace(cause, fNeedFileInfo: true).GetFrames().FirstOrDefault(frame => frame.GetFileName() is not null);
        return body with
        {
            Exception = cause.GetType().FullName,
            File = frame?.GetFileName(),
            Line = frame?.GetFileLineNumber(),
            Trace = cause.StackTrace?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [],
        };
    }

    private Task WriteBodyAsync(HttpContext context, int status, ErrorBody body)
    {
        var format = MediaTypes.Negotiate(context.Request);
        context.Response.StatusCode = status;
        if (format == ResponseFormat.Toon)
        {
            MediaTypes.AppendVaryAccept(context.Response.Headers);
        }

        if (HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.ContentType = format == ResponseFormat.Toon ? MediaTypes.ToonUtf8 : MediaTypes.JsonUtf8;
            return Task.CompletedTask;
        }

        if (format == ResponseFormat.Toon)
        {
            var bytes = Encoding.UTF8.GetBytes(ToonCodec.Encode(body, json.Value.SerializerOptions));
            context.Response.ContentType = MediaTypes.ToonUtf8;
            context.Response.ContentLength = bytes.Length;
            return context.Response.Body.WriteAsync(bytes, context.RequestAborted).AsTask();
        }

        return context.Response.WriteAsJsonAsync(body, json.Value.SerializerOptions, context.RequestAborted);
    }
}
