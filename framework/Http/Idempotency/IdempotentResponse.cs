using Larasharp.Framework.Http.Exceptions;

namespace Larasharp.Framework.Http.Idempotency;

/// <summary>Runs an idempotent action once, captures its response, and replays stored responses.</summary>
internal static class IdempotentResponse
{
    internal const string ReplayedHeader = "Idempotent-Replayed";
    public static async Task<object?> RunAsync(
        EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next,
        IdempotencyStore store,
        IdempotencyStore.Owner owner)
    {
        var context = invocation.HttpContext;
        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        var completed = false;
        try
        {
            await ExecuteAsync(invocation, next).ConfigureAwait(false);
            completed = true;
        }
        catch (HttpException error)
        {
            await context.RequestServices.GetRequiredService<ErrorRenderer>().WriteAsync(context, error).ConfigureAwait(false);
            completed = true;
        }
        finally
        {
            context.Response.Body = original;
            if (!completed)
            {
                store.Release(owner);
            }
        }

        var response = new StoredResponse(
            context.Response.StatusCode,
            context.Response.ContentType,
            context.Response.Headers.Location.ToString() is { Length: > 0 } location ? location : null,
            buffer.ToArray());
        store.Complete(owner, response);
        await original.WriteAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
        return Results.Empty;
    }

    public static Task WriteAsync(HttpContext context, StoredResponse response, bool replayed)
    {
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = response.ContentType;
        if (response.Location is not null)
        {
            context.Response.Headers.Location = response.Location;
        }

        if (replayed)
        {
            context.Response.Headers[ReplayedHeader] = "true";
        }

        return context.Response.Body.WriteAsync(response.Body, context.RequestAborted).AsTask();
    }

    private static async Task ExecuteAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var value = await next(invocation).ConfigureAwait(false);
        var result = value switch
        {
            IResult typed => typed,
            null => Results.Empty,
            string text => Results.Text(text),
            _ => Results.Json(value),
        };
        await result.ExecuteAsync(invocation.HttpContext).ConfigureAwait(false);
    }
}
