using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Support.Events;

internal static class DeferredEvents
{
    internal sealed record DeferredOrder(int Id);

    [AfterCommit]
    internal sealed record CommittedOrder(int Id);

    [AfterCommit]
    [InlineEvent]
    internal sealed record InlineCommittedOrder(int Id);

    internal abstract class JournalListener<TEvent>(Journal journal, string prefix, Func<TEvent, int> id) : IListener<TEvent>
        where TEvent : class
    {
        public Task HandleAsync(TEvent value, CancellationToken cancellationToken)
        {
            journal.Add($"{prefix}:{id(value)}");
            return Task.CompletedTask;
        }
    }

    [AfterCommit]
    internal sealed class AfterCommitOrderListener(Journal journal)
        : JournalListener<DeferredOrder>(journal, "after-commit", value => value.Id);

    internal sealed class ImmediateOrderListener(Journal journal)
        : JournalListener<DeferredOrder>(journal, "immediate", value => value.Id);

    internal sealed class CommittedOrderListener(Journal journal)
        : JournalListener<CommittedOrder>(journal, "committed", value => value.Id);

    [ShouldQueue]
    internal sealed class QueuedInlineCommittedListener(Journal journal)
        : JournalListener<InlineCommittedOrder>(journal, "queued-inline", value => value.Id);
}
