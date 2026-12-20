using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Support.Events;

internal static class EventOverhaulFixtures
{
    internal interface IAlphaBase { int Id { get; } }
    internal interface IZetaDerived : IAlphaBase;
    internal sealed record DerivedSignal(int Id) : IZetaDerived;

    internal sealed class SpecificityListener(Journal journal) : IListener<IAlphaBase>, IListener<IZetaDerived>
    {
        public Task HandleAsync(IAlphaBase value, CancellationToken cancellationToken)
        {
            journal.Add($"base:{value.Id}");
            return Task.CompletedTask;
        }

        public Task HandleAsync(IZetaDerived value, CancellationToken cancellationToken)
        {
            journal.Add($"derived:{value.Id}");
            return Task.CompletedTask;
        }
    }

    [InlineEvent]
    internal sealed class InlineGateEvent
    {
        public bool Cancelled { get; private set; }
        public void Cancel() => Cancelled = true;
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by event dispatcher.")]
    internal sealed class InlineGateListener : IListener<InlineGateEvent>
    {
        public Task HandleAsync(InlineGateEvent value, CancellationToken cancellationToken)
        {
            value.Cancel();
            return Task.CompletedTask;
        }
    }

    internal sealed class CancelChainEvent(CancellationTokenSource source)
    {
        public CancellationTokenSource Source { get; } = source;
    }

    internal sealed class CancelFirstListener(Journal journal) : IListener<CancelChainEvent>
    {
        public async Task HandleAsync(CancelChainEvent value, CancellationToken cancellationToken)
        {
            journal.Add("first");
            await value.Source.CancelAsync().ConfigureAwait(false);
        }
    }

    internal sealed class CancelSecondListener(Journal journal) : IListener<CancelChainEvent>
    {
        public Task HandleAsync(CancelChainEvent value, CancellationToken cancellationToken)
        {
            journal.Add("second");
            return Task.CompletedTask;
        }
    }

    internal sealed record QueuedOptionEvent(int Id, bool Enqueue = true, int? DelayOverrideSeconds = null, bool Fail = false);

    [ShouldQueue(Connection = "secondary", Queue = "emails", DelaySeconds = 15, Tries = 2, TimeoutSeconds = 30, FailOnTimeout = true, AfterCommit = false)]
    internal sealed class ConfigurableQueuedListener(Journal journal) : IQueuedListener<QueuedOptionEvent>
    {
        public bool ShouldQueue(QueuedOptionEvent value) => value.Enqueue;

        public TimeSpan? Delay(QueuedOptionEvent value) =>
            value.DelayOverrideSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

        public IReadOnlyList<TimeSpan> Backoff => [TimeSpan.FromSeconds(5)];

        public Task HandleAsync(QueuedOptionEvent value, CancellationToken cancellationToken)
        {
            journal.Add($"handle:{value.Id}");
            if (value.Fail)
                throw new InvalidOperationException($"fail:{value.Id}");
            return Task.CompletedTask;
        }

        public Task FailedAsync(QueuedOptionEvent value, Exception exception, CancellationToken cancellationToken)
        {
            journal.Add($"failed:{value.Id}:{exception.Message}");
            return Task.CompletedTask;
        }
    }

    internal sealed record DefaultHooksEvent(int Id, bool Fail = false);

    [ShouldQueue]
    internal sealed class DefaultHooksQueuedListener(Journal journal) : IQueuedListener<DefaultHooksEvent>
    {
        public Task HandleAsync(DefaultHooksEvent value, CancellationToken cancellationToken)
        {
            journal.Add($"default:{value.Id}");
            if (value.Fail)
                throw new InvalidOperationException("default-fail");
            return Task.CompletedTask;
        }
    }

    internal sealed record PlainFailEvent(int Id);

    [ShouldQueue(Tries = 1)]
    internal sealed class PlainFailingQueuedListener(Journal journal) : IListener<PlainFailEvent>
    {
        public Task HandleAsync(PlainFailEvent value, CancellationToken cancellationToken)
        {
            journal.Add($"plain:{value.Id}");
            throw new InvalidOperationException("plain-fail");
        }
    }

    internal sealed record NegativeBackoffEvent(int Id);

    [ShouldQueue]
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by event dispatcher.")]
    internal sealed class NegativeBackoffListener : IQueuedListener<NegativeBackoffEvent>
    {
        public IReadOnlyList<TimeSpan> Backoff => [TimeSpan.FromSeconds(-1)];

        public Task HandleAsync(NegativeBackoffEvent value, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
