using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Integration.Broadcasting;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Net.WebSockets;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

[Trait("Category", "Integration")]
public sealed class TenantBroadcastTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [Fact(Skip = "Requires disposable Redis service", SkipUnless = nameof(RedisBroadcastBackplaneTests.HasRedis), SkipType = typeof(RedisBroadcastBackplaneTests))]
    public Task QueuedEventReachesOnlyItsTenantOnTwoServersWithRedis() => TenancyDrivers.RunAsync(
        "sqlite",
        async workspace =>
        {
            await workspace.CreateTenantsAsync(Codes).ConfigureAwait(true);
            var first = await TenantBroadcastServer.StartAsync(workspace).ConfigureAwait(true);
            await using var firstLifetime = first.ConfigureAwait(true);
            var second = await TenantBroadcastServer.StartAsync(workspace).ConfigureAwait(true);
            await using var secondLifetime = second.ConfigureAwait(true);
            using var a1 = await SubscribeAsync(first, "aa").ConfigureAwait(true);
            using var a2 = await SubscribeAsync(second, "aa").ConfigureAwait(true);
            using var b1 = await SubscribeAsync(first, "bb").ConfigureAwait(true);
            using var b2 = await SubscribeAsync(second, "bb").ConfigureAwait(true);

            await PublishAsync(first, "1").ConfigureAwait(true);
            await ExpectAsync([a1, a2], "aa 1").ConfigureAwait(true);
            await ExpectAsync([b1, b2], "bb 1").ConfigureAwait(true);

            a2.Abort();
            using var again = await SubscribeAsync(first, "aa").ConfigureAwait(true);
            await PublishAsync(second, "2").ConfigureAwait(true);
            await ExpectAsync([a1, again], "aa 2").ConfigureAwait(true);
            await ExpectAsync([b1, b2], "bb 2").ConfigureAwait(true);
        },
        TenantQueue.EnvironmentOf("redis") + "\n" + TenantBroadcastServer.Environment);

    /// <summary>Queues the same event in every tenant and in central work, and lets a worker of the same server send it.</summary>
    private static async Task PublishAsync(TenancyWebApp app, string number)
    {
        var services = app.Web.Services;
        await services.GetRequiredService<ITenancy>().RunCentralAsync(central => QueueAsync(central, "central " + number)).ConfigureAwait(false);
        foreach (var code in Codes)
            await TenancyWorkspace.InTenantAsync(services, code, tenant => QueueAsync(tenant, $"{code} {number}")).ConfigureAwait(false);
        var worker = new Worker(services.GetRequiredService<QueueManager>(), new WorkerOptions());
        for (var jobs = 0; jobs <= Codes.Length; jobs++)
            Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(false));
    }

    private static Task<bool> QueueAsync(IServiceProvider services, string name) =>
        services.GetRequiredService<QueueManager>().DispatchAsync(
            BroadcastEventJob.Create(["orders"], name, new Dictionary<string, object?>(), socketId: null, connection: null), Token);

    private static async Task<ClientWebSocket> SubscribeAsync(TenancyWebApp app, string code)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", code + ".example.com");
        var (_, address) = BroadcastTestHost.GetServerEndpoints(app.Web, TenantBroadcastServer.AppKey);
        await socket.ConnectAsync(address, Token).ConfigureAwait(false);
        await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(false);
        await BroadcastTestHost.SendJsonAsync(socket, new { @event = "pusher:subscribe", data = new { channel = "orders" } }, Token).ConfigureAwait(false);
        Assert.Equal("pusher_internal:subscription_succeeded", EventOf(await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(false)));
        return socket;
    }

    /// <summary>Reads the next event of each socket. An event of another tenant arrives first, because the tests queue all of them together.</summary>
    private static async Task ExpectAsync(ClientWebSocket[] sockets, string expected)
    {
        foreach (var socket in sockets)
        {
            var received = await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(false);
            Assert.Equal(expected, EventOf(received));
            Assert.Equal("orders", received.GetProperty("channel").GetString());
        }
    }

    private static string? EventOf(JsonElement frame) => frame.GetProperty("event").GetString();
}
