using Larasharp.Framework.Http.Exceptions;

namespace Larasharp.Framework.Http.Idempotency;

/// <summary>Runs an idempotent action once, captures its response, and replays stored responses.</summary>
internal static class IdempotentResponse
{
    internal const string ReplayedHeader = "Idempotent-Replayed";
    public static async Task RunAsync(
        HttpContext context,
        RequestDelegate next,
        IdempotencyStore store,
        IdempotencyStore.Owner owner)
    {
        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        var completed = false;
        try
        {
            await next(context).ConfigureAwait(false);
            completed = true;
        }
        catch (HttpException error) when (error.Status != StatusCodes.Status422UnprocessableEntity)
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
}
