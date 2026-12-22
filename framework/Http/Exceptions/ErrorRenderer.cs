using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.ContentNegotiation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Text;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>The one place that writes error responses, for exceptions and for empty error statuses.</summary>
internal sealed class ErrorRenderer(
    MessageCatalog messages,
    ErrorReporter reporter,
    IHostEnvironment environment,
    IOptions<JsonOptions> json,
    IApplicationExceptionHandler exceptions) : IExceptionHandler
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
    public async Task WriteAsync(HttpContext context, Exception exception)
    {
        var mapped = exceptions.Map(exception);
        var error = ErrorTranslation.Translate(mapped, messages);
        reporter.ReportStatus(error.Status);
        try
        {
            using (HttpErrorReportSink.BeginScope(context, error))
            {
                await exceptions.ReportAsync(exception, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception reportError) when (reportError is not OutOfMemoryException)
        {
            // Never let reporter errors or disconnects prevent rendering the HTTP error response.
        }

        foreach (var (name, value) in error.Headers)
        {
            context.Response.Headers[name] = value;
        }

        var initial = BuildResult(context, mapped, error);
        var customized = exceptions.CustomizeResponse(initial, mapped, context);
        var finalResult = ToResult(context, mapped, error, customized, initial);
        await finalResult.ExecuteAsync(context).ConfigureAwait(false);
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
        var body = new ErrorBody(messages.Get(ErrorCodes.MessageKey(code)), code, context.TraceIdentifier);
        return CreateBodyResult(context, status, body, exception: null).ExecuteAsync(context);
    }

    private IResult BuildResult(HttpContext context, Exception mapped, HttpException error)
    {
        if (exceptions.Render(mapped, context) is { } rendered)
        {
            return ToResult(context, mapped, error, rendered, fallback: null);
        }

        var body = new ErrorBody(Message(error), error.Code, context.TraceIdentifier)
        {
            Errors = error.Errors.Count > 0 ? error.Errors : null,
        };
        return CreateBodyResult(context, error.Status, error.Status >= 500 ? WithDetails(body, error) : body, mapped);
    }

    private IResult ToResult(HttpContext context, Exception mapped, HttpException error, object candidate, IResult? fallback) =>
        candidate switch
        {
            IResult result => result,
            ErrorBody customBody => CreateBodyResult(context, error.Status, customBody, mapped),
            string text => Results.Text(text, "text/plain", Encoding.UTF8, error.Status),
            _ => fallback ?? Results.Json(candidate, json.Value.SerializerOptions, statusCode: error.Status),
        };

    private ErrorBodyResult CreateBodyResult(HttpContext context, int status, ErrorBody body, Exception? exception)
    {
        var negotiated = MediaTypes.Negotiate(context.Request);
        var forceJson = exception is not null ? exceptions.ShouldRenderJson(context, exception) : null;
        var format = forceJson == true ? ResponseFormat.Json : negotiated;
        var plainText = forceJson == false && negotiated != ResponseFormat.Toon;
        return new ErrorBodyResult(status, body, format, plainText, json.Value.SerializerOptions);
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
}
