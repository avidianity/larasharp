using System.Text.Json;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Queue;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Integration.MultiServer;

[ApiController]
[DisableThrottle]
internal sealed class ClusterProofController(QueueManager queue, CacheStore cache)
    : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/proof/ping")]
    public IActionResult Ping() =>
        Ok(new { node = Environment.GetEnvironmentVariable("PROOF_NODE_NAME"), ok = true });

    [HttpPost("/proof/enqueue")]
    public async Task<IActionResult> EnqueueAsync(CancellationToken cancellationToken)
    {
        using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
        var jobId = doc.RootElement.GetProperty("jobId").GetString()!;
        var holdMs = doc.RootElement.TryGetProperty("holdMs", out var h) ? h.GetInt32() : 0;
        var prefix = Environment.GetEnvironmentVariable("PROOF_PREFIX")!;
        await queue.DispatchAsync(new ClusterProofJob { JobId = jobId, HoldMilliseconds = holdMs, ProofPrefix = prefix }, cancellationToken).ConfigureAwait(false);
        return Ok(new { queued = jobId });
    }

    [HttpPost("/proof/acquire-lock")]
    public async Task<IActionResult> AcquireLockAsync(CancellationToken cancellationToken)
    {
        using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
        var key = doc.RootElement.GetProperty("key").GetString()!;
        var ttlSeconds = doc.RootElement.GetProperty("ttlSeconds").GetInt32();
        var hold = doc.RootElement.TryGetProperty("hold", out var h) && h.GetBoolean();
        var handle = await cache.Lock(key, TimeSpan.FromSeconds(ttlSeconds)).AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (handle is null)
            return Conflict(new { acquired = false });
        if (!hold)
            await handle.DisposeAsync().ConfigureAwait(false);
        return Ok(new { acquired = true, node = Environment.GetEnvironmentVariable("PROOF_NODE_NAME") });
    }
}
