using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Tenancy.Routing;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Broadcasts from a tenant or from central work, and changes tenants while clients are connected.</summary>
internal sealed class TenantBroadcastController(IBroadcaster broadcaster, TenancyWorkspace workspace, Handshakes handshakes) : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPost("/broadcast/{channel}/{value}")]
    public Task Broadcast(string channel, string value, CancellationToken cancellationToken) =>
        broadcaster.BroadcastAsync([channel], "saved", new Dictionary<string, object?> { ["value"] = value }, cancellationToken: cancellationToken);

    [HttpPost("/central/broadcast/{channel}/{value}")]
    [CentralRoute]
    public Task BroadcastCentrally(string channel, string value, CancellationToken cancellationToken) => Broadcast(channel, value, cancellationToken);

    [HttpPost("/central/command/{name}/{code}")]
    [CentralRoute]
    public Task RunCommand(string name, string code) => workspace.RunAsync("tenant:" + name, code);

    [HttpGet("/central/handshakes/{code}")]
    [CentralRoute]
    public int CountHandshakes(string code) => handshakes.CountFor(code + ".example.com");
}
