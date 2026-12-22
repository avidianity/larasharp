using System.Diagnostics.CodeAnalysis;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Http.Authorization;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Queue;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Bootstrap;

[Route("v1/journey")]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by ASP.NET Core MVC.")]
internal sealed class JourneyController(
    JourneyState state,
    IContextRepository context,
    Log log,
    QueueManager queue,
    IEventDispatcher events,
    IBroadcaster broadcaster,
    IMailManager mail,
    ISignedUrlGenerator signer,
    IProcessFactory processes,
    ICommandDispatcher commands) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost("orders")]
    [Auth("jwt")]
    [Can("orders.create")]
    [Idempotent(true)]
    [SuppressMessage("Usage", "CA2234:Pass system uri objects instead of strings", Justification = "Exercises string TemporarySign API.")]
    public async Task<IActionResult> CreateOrder([FromBody] CreateJourneyOrderRequest input, CancellationToken cancellationToken)
    {
        var execution = state.IncrementOrders();
        var actor = Gate.Actor.Name;
        context
            .Add("tenant", "acme")
            .Add("actor", actor)
            .Add("order_ref", input.Reference)
            .AddHidden("audit_secret", "top-secret-token-42");

        await log.WriteAsync(
            Severity.Info,
            "journey.order.created",
            new Dictionary<string, object> { ["quantity"] = input.Quantity },
            cancellationToken).ConfigureAwait(false);

        var processResult = await processes.RunAsync("echo", ["order", input.Reference], cancellationToken: cancellationToken).ConfigureAwait(false);
        var receiptTarget = $"{Request.Scheme}://{Request.Host}/v1/journey/receipt?reference={Uri.EscapeDataString(input.Reference)}";
        var signedUrl = signer.TemporarySign(receiptTarget, TimeSpan.FromMinutes(10));

        await queue.DispatchAsync(new ProcessJourneyOrderJob { Reference = input.Reference }, cancellationToken).ConfigureAwait(false);
        await events.DispatchAsync(new JourneyOrderCreatedEvent(input.Reference, actor, signedUrl), cancellationToken).ConfigureAwait(false);
        await broadcaster.BroadcastEventAsync(new JourneyOrderBroadcastEvent(input.Reference, actor), cancellationToken: cancellationToken).ConfigureAwait(false);
        await mail.QueueAsync(new Email(input.CustomerEmail, $"Order {input.Reference}", "Confirmed"), cancellationToken).ConfigureAwait(false);

        return Created($"/v1/journey/orders/{input.Reference}", new
        {
            reference = input.Reference,
            actor,
            quantity = input.Quantity,
            execution,
            signed_url = signedUrl,
            process_output = processResult.Output.Trim(),
        });
    }

    [HttpGet("receipt")]
    [Signed]
    public OkObjectResult Receipt([FromQuery] string? reference) => Ok(new { verified = true, reference });

    [HttpPost("mapped-error")]
    [Idempotent(true)]
    public OkObjectResult MappedError([FromQuery] string mode) => mode switch
    {
        "validation" => throw new JourneyState.ValidationDomainException("Order payload rejected by domain."),
        "unauthorized" => throw new JourneyState.UnauthorizedDomainException("Session expired."),
        "forbidden" => throw new JourneyState.ForbiddenDomainException("Restricted operation."),
        _ => Ok(new { recovered = true, executions = state.IncrementRecoveries() }),
    };

    [HttpGet("ping")]
    public OkObjectResult Ping() => Ok(new { ok = true });

    [HttpGet("health")]
    public OkObjectResult Health() => Ok(new { healthy = true });

    [HttpGet("console-probe")]
    public async Task<OkObjectResult> ConsoleProbe([FromQuery] string text, CancellationToken cancellationToken)
    {
        var result = await commands.CallAsync<JourneyEchoCommand>([text], cancellationToken: cancellationToken).ConfigureAwait(false);
        return Ok(new { exit_code = result.ExitCode, output = result.Output.Trim() });
    }
}
