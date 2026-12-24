using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Feature.OpenApi;

internal sealed class UlidContractController : Larasharp.Framework.Http.Controllers.Controller
{
    internal readonly struct OrderTag;

    internal sealed record UlidFilterQuery(
        [property: FromQuery(Name = "from_id")] Ulid? FromId,
        Ulid? ToId);

    internal sealed record UlidContractInput(
        Ulid Id,
        Ulid? OptionalId,
        PatchField<Ulid> PatchId,
        string TextUlid,
        UlidId<OrderTag> TypedUlid,
        EntityId<OrderTag> TypedEntity);

    [HttpPost("/ulid-contract/{id}")]
    public OkObjectResult Save(
        Ulid id,
        [FromQuery(Name = "after_id")] Ulid? after,
        [FromHeader(Name = "X-Order")] Ulid? headerOrder,
        [FromQuery] UlidFilterQuery filter,
        [FromBody] UlidContractInput input) =>
        Ok(new { id, after, headerOrder, filter, input.TextUlid });

    [HttpGet("/ulid-contract/typed/{ulidId}/{entityId}")]
    public OkObjectResult GetTyped(
        UlidId<OrderTag> ulidId,
        EntityId<OrderTag> entityId,
        [FromQuery(Name = "cursor_ulid")] UlidId<OrderTag>? cursorUlid,
        [FromQuery(Name = "cursor_entity")] EntityId<OrderTag>? cursorEntity) =>
        Ok(new { ulidId, entityId, cursorUlid, cursorEntity });
}
