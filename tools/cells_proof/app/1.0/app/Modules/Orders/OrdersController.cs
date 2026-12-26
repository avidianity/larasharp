using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Mvc;
using Shop.App.Support;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace Shop.App.Modules.Orders;

[Auth]
[Route("orders/{number:long}")]
internal sealed class OrdersController(IDatabaseConnection database, QueueManager queue, ITenancy tenancy) : Controller
{
    [HttpPost]
    public async Task<IActionResult> Create(long number, [FromQuery] int hold, CancellationToken cancellationToken)
    {
        await database.WithContextAsync(new DatabaseSessionContext(User.Identity!.Name ?? "client", "order"), db => db.ExecuteAsync(
            $"insert into orders (number, cell) values ({number}, {Journal.Cell})", cancellationToken), cancellationToken);
        await queue.DispatchAsync(hold > 0 ? new ProcessOrder { Number = number, Milliseconds = hold } : new ProcessOrder { Number = number }, cancellationToken);
        return await Answer(1, cancellationToken);
    }

    [HttpGet]
    public async Task<IActionResult> Read(long number, CancellationToken cancellationToken) =>
        await Answer(await database.ScalarAsync<long>($"select count(*) from orders where number = {number}", cancellationToken), cancellationToken);

    private async Task<IActionResult> Answer(long count, CancellationToken cancellationToken) => Ok(new
    {
        tenant = tenancy.Required.Code,
        cell = Journal.Cell,
        version = Journal.Version,
        database = await database.ScalarAsync<string>($"select current_database()::text", cancellationToken),
        count,
    });
}
