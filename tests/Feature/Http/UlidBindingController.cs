using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Feature.Http;

internal sealed class UlidBindingController : Larasharp.Framework.Http.Controllers.Controller
{
    internal readonly struct OrderTag;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "JSON creates it.")]
    internal sealed record UlidBody(Ulid Id, UlidId<OrderTag>? Typed, EntityId<OrderTag>? Entity, LegacyId<OrderTag>? Legacy);

    [HttpGet("/ulids/{id}")]
    public OkObjectResult GetUlid(Ulid id, [FromQuery] Ulid? after) =>
        Ok(new { id, after });

    [HttpGet("/ulids/typed/{id}")]
    public OkObjectResult GetTypedUlid(UlidId<OrderTag> id) =>
        Ok(new { id });

    [HttpPost("/ulids")]
    public OkObjectResult PostUlids(UlidBody body) =>
        Ok(body);

    [HttpGet("/guids/{id}")]
    public OkObjectResult GetGuid(Guid id, [FromQuery] Guid? after) =>
        Ok(new { id, after });
}
