using Larasharp.Framework.Http.Controllers;
using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Feature.Http;

internal sealed class UlidBindingController : Larasharp.Framework.Http.Controllers.Controller
{
    internal readonly struct OrderTag;

    [HttpGet("/ulids/{id}")]
    public OkObjectResult GetUlid(Ulid id, [FromQuery] Ulid? after) =>
        Ok(new { id, after });

    [HttpGet("/ulids/typed/{id}")]
    public OkObjectResult GetTypedUlid(UlidId<OrderTag> id) =>
        Ok(new { id = id.ToString() });

    [HttpGet("/guids/{id}")]
    public OkObjectResult GetGuid(Guid id, [FromQuery] Guid? after) =>
        Ok(new { id, after });
}
