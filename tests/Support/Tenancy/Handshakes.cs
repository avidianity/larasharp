using Microsoft.AspNetCore.Hosting;
using System.Collections.Concurrent;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Counts the WebSocket handshakes of each hostname.</summary>
internal sealed class Handshakes : IStartupFilter
{
    private readonly ConcurrentQueue<string> hosts = new();

    internal int CountFor(string host) => hosts.Count(known => known == host);

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => pipeline =>
    {
        pipeline.Use((context, inner) =>
        {
            if (context.Request.Path.StartsWithSegments("/app", StringComparison.Ordinal))
                hosts.Enqueue(context.Request.Host.Host);
            return inner(context);
        });
        next(pipeline);
    };
}
