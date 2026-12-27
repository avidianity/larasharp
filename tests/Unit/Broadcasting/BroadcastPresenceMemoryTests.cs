using System.Collections.Concurrent;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

[Collection(BroadcastBurstGroup.Name)]
public sealed class BroadcastPresenceMemoryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NonReadingClientPresenceSubscribeFloodStaysBoundedInMemoryAndQueueCountersReturnToZero()
    {
        // Part A: Verify BroadcastOutboundQueue byte and frame counters return to zero across markers, deltas, and text frames.
        var queue = new BroadcastOutboundQueue(ordinaryCapacity: 16, protectedCapacity: 16, maxBytes: 128);
        Assert.False(queue.TryEnqueue("ordinary-msg", isProtected: false));
        Assert.False(queue.TryEnqueuePresenceSnapshot("presence-a", generation: 1));
        Assert.False(queue.TryEnqueue("delta-a", isProtected: true, presenceDeltaChannel: "presence-a"));
        Assert.False(queue.TryEnqueuePresenceSnapshot("presence-b", generation: 1));
        queue.CancelPendingPresenceSnapshots("presence-b");
        queue.DiscardPresenceDeltas("presence-a");

        Assert.Equal(1, queue.OrdinaryCount);
        Assert.Equal(1, queue.ProtectedCount);
        Assert.Equal(12, queue.QueuedBytes);
        Assert.Equal(0, queue.InFlightBytes);

        var first = await queue.DequeueItemAsync(Token);
        Assert.Equal("ordinary-msg", first?.Payload);
        Assert.Equal(12, queue.InFlightBytes);
        queue.CompleteInFlight();

        var second = await queue.DequeueItemAsync(Token);
        Assert.Null(second?.Payload);
        Assert.Equal("presence-a", second?.PresenceSnapshotChannel);
        Assert.Equal(0, queue.InFlightBytes);
        queue.CompleteInFlight();

        Assert.Equal(0, queue.OrdinaryCount);
        Assert.Equal(0, queue.ProtectedCount);
        Assert.Equal(0, queue.QueuedBytes);
        Assert.Equal(0, queue.InFlightBytes);

        // Part B: 8,000 alternating unsubscribe/subscribe operations across 10 1,000-member channels by a non-reading client.
        var index = new BroadcastSubscriptionIndex();
        var clients = new ConcurrentDictionary<string, BroadcastClientConnection>(StringComparer.Ordinal);
        var seedConnections = new List<BroadcastClientConnection>(1000);
        var channels = Enumerable.Range(0, 10).Select(static i => $"presence-mem.{i}").ToArray();
        using var infoDoc = JsonDocument.Parse("{\"name\":\"Member\"}");
        var infoElement = infoDoc.RootElement.Clone();

        var options = new WebSocketBroadcastOptions { MaxPresenceMembers = 0 };
        using var sharedSeedSocket = new BroadcastTestWebSocket(recordSent: false);
        try
        {
            for (var i = 0; i < 1000; i++)
            {
                var conn = new BroadcastClientConnection($"10.{i}", sharedSeedSocket);
                clients[conn.SocketId] = conn;
                seedConnections.Add(conn);
                var member = new PresenceMember($"u{i}", infoElement);
                foreach (var ch in channels)
                    index.TryRegisterAndNotify(options, conn, ch, member, clients, static () => { }, out _, out _, out _);
            }

            using var nonReaderSocket = new BroadcastTestWebSocket(recordSent: false);
            using var nonReader = new BroadcastClientConnection("99.1", nonReaderSocket);
            clients[nonReader.SocketId] = nonReader;
            var attackerMember = new PresenceMember("attacker", infoElement);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var baselineBytes = GC.GetTotalMemory(forceFullCollection: true);

            for (var i = 0; i < 8000; i++)
            {
                var ch = channels[i % channels.Length];
                index.TryRegisterAndNotify(options, nonReader, ch, attackerMember, clients, static () => { }, out _, out _, out _);
                index.UnsubscribeAndNotify(nonReader, ch, clients, static () => { });
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var peakDeltaMb = (GC.GetTotalMemory(forceFullCollection: true) - baselineBytes) / (1024.0 * 1024.0);
            Assert.True(peakDeltaMb < 40.0, $"Non-reading subscribe/unsubscribe flood retained {peakDeltaMb:F2} MB.");
        }
        finally
        {
            foreach (var conn in seedConnections)
                conn.Dispose();
        }
    }
}
