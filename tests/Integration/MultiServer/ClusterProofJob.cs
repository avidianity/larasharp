using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis.Contracts;

namespace Larasharp.Tests.Integration.MultiServer;

internal sealed class ClusterProofJob : Job
{
    public string JobId { get; set; } = "";
    public int HoldMilliseconds { get; set; }
    public string ProofPrefix { get; set; } = "";

    protected internal override int? Tries => 3;

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var redis = context.Services!.GetRequiredService<IRedisManager>().Connection();
        var nodeName = Environment.GetEnvironmentVariable("PROOF_NODE_NAME") ?? "unknown";
        var attempt = await redis.IncrementAsync($"{ProofPrefix}:job:attempts:{JobId}").ConfigureAwait(false);
        await redis.ListPushRightAsync($"{ProofPrefix}:job:started:{JobId}", nodeName).ConfigureAwait(false);
        if (attempt == 1 && HoldMilliseconds > 0)
            await Task.Delay(HoldMilliseconds, cancellationToken).ConfigureAwait(false);
        await redis.SetAddAsync($"{ProofPrefix}:jobs:done", JobId).ConfigureAwait(false);
    }
}
