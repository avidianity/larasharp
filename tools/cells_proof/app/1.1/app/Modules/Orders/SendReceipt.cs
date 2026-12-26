using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Shop.App.Support;

namespace Shop.App.Modules.Orders;

internal sealed class SendReceipt : Job
{
    public required long Number { get; init; }

    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        var services = context.Services!;
        var tenant = services.GetRequiredService<ITenancy>().Required.Code;
        Journal.Write("receipt-start", tenant, $"{Number}");
        await services.GetRequiredService<IDatabaseConnection>().WithContextAsync(new DatabaseSessionContext("queue", "order"), db => db.ExecuteAsync(
            $"update orders set receipt_sent_at = clock_timestamp() where number = {Number}", cancellationToken), cancellationToken).ConfigureAwait(false);
        Journal.Write("receipt-end", tenant, $"{Number}");
    }
}
