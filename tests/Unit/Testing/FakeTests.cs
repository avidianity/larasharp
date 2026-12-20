using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Testing;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class FakeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EventFakeThrowsInvalidOperationWhenForwardingDirectlyWithoutInner()
    {
        var services = new ServiceCollection();
        var fake = EventFake.Register(services, typeof(OtherEvent));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.DispatchAsync(new SampleEvent(), Token));
        await fake.DispatchAsync(new OtherEvent(), Token);
        fake.AssertDispatched<OtherEvent>();
    }

    [Fact]
    public void EventFakeRejectsNullEventTypes()
    {
        var inner = new DummyDispatcher();
        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => new EventFake(inner, [null!]));
        Assert.Throws<ArgumentException>(() => EventFake.Only(inner, [null!]));
        Assert.Throws<ArgumentException>(() => EventFake.Register(services, [null!]));
        var fake = new EventFake(inner);
        Assert.Throws<ArgumentException>(() => fake.Except([null!]));
    }

    [Fact]
    public async Task EventFakeHonorsCancelledTokenWhenFaking()
    {
        var fake = new EventFake();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => fake.DispatchAsync(new SampleEvent(), cancelled.Token));
        fake.AssertNothingDispatched();
    }

    [Fact]
    public async Task QueueFakeGuardsConstructorPayloadAndCancellation()
    {
        Assert.Throws<ArgumentNullException>(() => new QueueFake(null!));

        var fake = new QueueFake(new JobRegistry());
        await Assert.ThrowsAsync<ArgumentNullException>(() => fake.PushAsync(null!, DateTimeOffset.UtcNow, Token));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = "sample", Data = "{}" };
        await Assert.ThrowsAsync<OperationCanceledException>(() => fake.PushAsync(payload, DateTimeOffset.UtcNow, cancelled.Token));
        fake.AssertNothingPushed();
    }

    private sealed record SampleEvent;
    private sealed record OtherEvent;

    private sealed class DummyDispatcher : IEventDispatcher
    {
        public Task DispatchAsync(object value, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

        public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
    }
}
