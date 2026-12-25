using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using System.Net;
using Yarp.ReverseProxy.Forwarder;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>Sends a request to its cell, or answers with a short text that names neither cells nor tenants.</summary>
internal sealed class RequestRouter(
    RouteTable table, RouteChoice choice, IHttpForwarder forwarder, CellClient client, CellTransformer transformer, RouterHeart heart)
{
    private static readonly ForwarderRequestConfig Config = new()
    {
        Version = HttpVersion.Version11,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        ActivityTimeout = TimeSpan.FromMinutes(15),
    };

    internal async Task RouteAsync(HttpContext context)
    {
        if (HealthOf(context.Request) is { } health)
        {
            await AnswerAsync(context, health).ConfigureAwait(false);
            return;
        }

        var route = table.Current is { } map ? choice.Find(context.Request, map) : new Route(null, StatusCodes.Status503ServiceUnavailable);
        if (route.Address is not { } address)
        {
            await AnswerAsync(context, route.Refusal).ConfigureAwait(false);
            return;
        }

        // A socket never finishes alone, so it ends when the router stops.
        var end = IsSocket(context) ? heart.Closing : CancellationToken.None;
        var error = await forwarder.SendAsync(context, address, client.Invoker, Config, transformer, end).ConfigureAwait(false);
        if (error != ForwarderError.None && !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            await AnswerAsync(context, StatusOf(error, context.Response.StatusCode)).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the health of the router itself, or null for other requests.
    /// A host with a tenant and the hosts of the application keep their own health routes, so the load balancer asks by address.
    /// </summary>
    private int? HealthOf(HttpRequest request)
    {
        var isReady = request.Path.Equals("/health/ready", StringComparison.OrdinalIgnoreCase);
        if (!isReady && !request.Path.Equals("/health/live", StringComparison.OrdinalIgnoreCase))
            return null;
        if (table.Last is { } map && choice.Find(request, map).Refusal != StatusCodes.Status404NotFound)
            return null;
        return !isReady || table.IsReady ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;
    }

    /// <summary>A cell that nobody can reach gives the same status, whether it refuses the connection or does not answer it.</summary>
    private static int StatusOf(ForwarderError error, int status) =>
        error == ForwarderError.RequestTimedOut ? StatusCodes.Status502BadGateway : status;

    private static bool IsSocket(HttpContext context) =>
        context.Features.Get<IHttpUpgradeFeature>() is { IsUpgradableRequest: true }
        || context.Features.Get<IHttpExtendedConnectFeature>() is { IsExtendedConnect: true };

    private static Task AnswerAsync(HttpContext context, int status)
    {
        var response = context.Response;
        response.StatusCode = status;
        response.ContentType = "text/plain; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        if (status == StatusCodes.Status503ServiceUnavailable)
            response.Headers[HeaderNames.RetryAfter] = "5";
        return response.WriteAsync(TextOf(status));
    }

    private static string TextOf(int status) => status switch
    {
        StatusCodes.Status200OK => "OK",
        StatusCodes.Status400BadRequest => "The request is not valid.",
        StatusCodes.Status404NotFound => "This address is unknown.",
        StatusCodes.Status502BadGateway => "The application does not answer.",
        StatusCodes.Status503ServiceUnavailable => "The service is not available at the moment. Try again soon.",
        _ => "The request could not be completed.",
    };
}
