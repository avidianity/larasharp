using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Bootstrap;

[Route("v1/fullstack")]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by ASP.NET Core MVC.")]
internal sealed class FullStackController(
    IDatabaseConnection db,
    IContextRepository context,
    IEventDispatcher events,
    QueueManager queue) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost("orders")]
    [Auth("jwt")]
    public async Task<OkObjectResult> CreateOrder(
        [FromQuery] string reference,
        [FromQuery] bool rollback,
        CancellationToken cancellationToken)
    {
        var beforeWrite = await db.ScalarAsync<string>(
            SqlQuery.Raw("select current_setting('application_name')"),
            cancellationToken).ConfigureAwait(false);

        var actor = Gate.Actor.Name;
        context
            .Add("tenant", "fullstack-acme")
            .Add("actor", actor)
            .AddHidden("audit_secret", "fullstack-hidden-99");

        await WriteOrderInTransactionAsync(reference, actor, rollback, cancellationToken).ConfigureAwait(false);

        var afterWrite = await db.ScalarAsync<string>(
            SqlQuery.Raw("select current_setting('application_name')"),
            cancellationToken).ConfigureAwait(false);

        return Ok(new
        {
            reference,
            before_write = beforeWrite,
            after_write = afterWrite,
            trace_id = Activity.Current?.TraceId.ToString(),
        });
    }

    [HttpGet("pool")]
    [Auth("jwt")]
    public async Task<OkObjectResult> CurrentPool(CancellationToken cancellationToken)
    {
        var pool = await db.ScalarAsync<string>(
            SqlQuery.Raw("select current_setting('application_name')"),
            cancellationToken).ConfigureAwait(false);
        return Ok(new { pool });
    }

    private async Task WriteOrderInTransactionAsync(
        string reference,
        string actor,
        bool rollback,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        await DatabaseTransaction.RunAsync(db.WriteSource, async _ =>
        {
            await db.ExecuteAsync(
                SqlQuery.From($"insert into journey_orders (reference, actor) values ({reference}, {actor})"),
                cancellationToken).ConfigureAwait(false);

            await events.DispatchAsync(
                new FullStackOrderCommittedEvent(reference, actor),
                cancellationToken).ConfigureAwait(false);

            await queue.DispatchAsync(
                new PersistOrderAuditJob { Reference = reference },
                new DispatchOptions { AfterCommit = true },
                cancellationToken).ConfigureAwait(false);

            if (rollback)
                throw new InvalidOperationException("Intentional transaction rollback.");
        }, cancellationToken).ConfigureAwait(false);
    }
}
