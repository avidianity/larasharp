using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Support.Events;

internal static class ReceiptEvents
{
    internal interface IReceipt { int Id { get; } }
    internal sealed record Ticket(int Id) : IReceipt;
    internal readonly record struct StructReceipt(int Id) : IReceipt;
    [InlineEvent]
    internal sealed record PrivateTicket(int Id) : IReceipt;
    internal sealed record Receipt(int Id) : IReceipt;

    internal sealed class InlineReceipt(Journal journal) : IListener<IReceipt>, IListener<Receipt>
    {
        public Task HandleAsync(IReceipt value, CancellationToken cancellationToken)
        {
            Assert.IsNotType<Receipt>(value);
            journal.Add($"inline:{value.Id}");
            return Task.CompletedTask;
        }

        public Task HandleAsync(Receipt value, CancellationToken cancellationToken)
        {
            journal.Add($"inline:{value.Id}");
            return Task.CompletedTask;
        }
    }

    [ShouldQueue]
    internal sealed class QueuedReceipt(Journal journal) : IListener<IReceipt>
    {
        public Task HandleAsync(IReceipt value, CancellationToken cancellationToken)
        {
            journal.Add($"queued:{value.Id}");
            return Task.CompletedTask;
        }
    }
}
