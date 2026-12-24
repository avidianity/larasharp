using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Feature.OpenApi;

internal sealed class UlidContractController : Larasharp.Framework.Http.Controllers.Controller
{
    internal sealed record UlidContractInput(
        Ulid Id,
        Ulid? OptionalId,
        PatchField<Ulid> PatchId,
        string TextUlid);

    [HttpPost("/ulid-contract/{id}")]
    public OkObjectResult Save(Ulid id, [FromQuery] Ulid? after, [FromBody] UlidContractInput input) =>
        Ok(new { id, after, input.TextUlid });
}
