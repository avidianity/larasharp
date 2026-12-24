using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Broadcasting;
using Xunit;
using static Larasharp.Tests.Support.Broadcasting.BroadcastPresenceTestSupport;

namespace Larasharp.Tests.Unit.Broadcasting;

public sealed class BroadcastPresenceMemberTests
{
    private const string ChannelName = "presence-member.1";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(61, true)]
    [InlineData(62, false)]
    [InlineData(63, false)]
    public async Task DeeplyNestedUserInfoNeverBreaksTheSnapshotOfOtherSubscribers(int depth, bool accepted)
    {
        await using var hub = CreateHub();
        var nested = CreateObservingSocket();
        var other = CreateObservingSocket();
        var runs = Task.WhenAll(RunAndDisposeWebSocketAsync(hub, nested.Socket, Token), RunAndDisposeWebSocketAsync(hub, other.Socket, Token));
        try
        {
            var nestedId = await nested.SocketId.Task.WaitAsync(Deadline, Token);
            var userInfo = new string('[', depth) + new string(']', depth);
            var auth = BroadcastSigning.Authorize(
                "app-key", new("app-secret"), ChannelName, nestedId, $$"""{"user_id":"nested","user_info":{{userInfo}}}""");
            nested.Socket.EnqueueIncoming(JsonSerializer.Serialize(new
            {
                @event = "pusher:subscribe",
                data = new { channel = ChannelName, auth = auth.Auth, channel_data = auth.ChannelData },
            }));
            await WaitForEventAsync(nested.Socket, accepted ? "pusher_internal:subscription_succeeded" : "pusher:subscription_error");

            EnqueuePresenceSubscribe(other.Socket, ChannelName, await other.SocketId.Task.WaitAsync(Deadline, Token), "other", "Other");
            await other.Subscribed.Task.WaitAsync(Deadline, Token);

            var members = ReplayPusherPresence(other.Socket.SentFrames).Members;
            Assert.True(members.SetEquals(accepted ? ["nested", "other"] : ["other"]));
            Assert.Null(nested.Socket.LastCloseStatus);
            Assert.Null(other.Socket.LastCloseStatus);
        }
        finally
        {
            nested.Socket.AbortWithWebSocketException();
            other.Socket.AbortWithWebSocketException();
            await runs.WaitAsync(Deadline, Token);
        }
    }

    [Fact]
    public async Task ResubscribingAsAnotherMemberRemovesThePreviousMember()
    {
        await using var hub = CreateHub();
        var observer = CreateObservingSocket();
        var changing = CreateObservingSocket();
        var runs = Task.WhenAll(RunAndDisposeWebSocketAsync(hub, observer.Socket, Token), RunAndDisposeWebSocketAsync(hub, changing.Socket, Token));
        try
        {
            EnqueuePresenceSubscribe(observer.Socket, ChannelName, await observer.SocketId.Task.WaitAsync(Deadline, Token), "observer", "Observer");
            await observer.Subscribed.Task.WaitAsync(Deadline, Token);

            var changingId = await changing.SocketId.Task.WaitAsync(Deadline, Token);
            EnqueuePresenceSubscribe(changing.Socket, ChannelName, changingId, "u1", "First");
            await WaitForMembersAsync(observer.Socket, "observer", "u1");
            EnqueuePresenceSubscribe(changing.Socket, ChannelName, changingId, "u2", "Second");
            await WaitForMembersAsync(observer.Socket, "observer", "u2");

            changing.Socket.AbortWithWebSocketException();
            await WaitForMembersAsync(observer.Socket, "observer");
        }
        finally
        {
            observer.Socket.AbortWithWebSocketException();
            changing.Socket.AbortWithWebSocketException();
            await runs.WaitAsync(Deadline, Token);
        }
    }

    private static BroadcastWebSocketHub CreateHub() =>
        new(new WebSocketBroadcastOptions { Key = "app-key", Secret = new("app-secret") });

    private static async Task WaitForEventAsync(BroadcastTestWebSocket socket, string eventName)
    {
        await WaitUntilAsync(() => HasEvent(socket, eventName), Deadline, Token).ConfigureAwait(false);
        Assert.True(HasEvent(socket, eventName), $"Expected event '{eventName}'.");
    }

    private static bool HasEvent(BroadcastTestWebSocket socket, string eventName) =>
        socket.SentFrames.Any(f => f.Contains(eventName, StringComparison.Ordinal));

    private static async Task WaitForMembersAsync(BroadcastTestWebSocket socket, params string[] expected)
    {
        await WaitUntilAsync(() => ReplayPusherPresence(socket.SentFrames).Members.SetEquals(expected), Deadline, Token).ConfigureAwait(false);
        Assert.Equal(expected.Order(StringComparer.Ordinal), ReplayPusherPresence(socket.SentFrames).Members.Order(StringComparer.Ordinal));
    }
}
