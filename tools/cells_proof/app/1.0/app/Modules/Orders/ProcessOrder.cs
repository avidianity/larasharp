using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Shop.App.Support;

namespace Shop.App.Modules.Orders;

internal sealed class ProcessOrder : Job
{
    public required long Number { get; init; }

    public int Milliseconds { get; init; } = 20;

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var services = context.Services!;
        var tenant = services.GetRequiredService<ITenancy>().Required.Code;
        Journal.Write("job-start", tenant, $"{Number}");
        await Task.Delay(Milliseconds, cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<IDatabaseConnection>().WithContextAsync(new DatabaseSessionContext("queue", "order"), db => db.ExecuteAsync(
            $"update orders set processed_at = clock_timestamp() where number = {Number}", cancellationToken), cancellationToken).ConfigureAwait(false);
        await services.GetRequiredService<IEventDispatcher>().DispatchAsync(new OrderProcessed(Number), cancellationToken).ConfigureAwait(false);
        Journal.Write("job-end", tenant, $"{Number}");
    }
}
