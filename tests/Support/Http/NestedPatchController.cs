using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1")]
internal sealed class NestedPatchController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPatch("nested-orders")]
    public OkObjectResult UpdateOrder(UpdateOrderPatch input) => Ok(input);

    [HttpPatch("nested-patch-orders")]
    public OkObjectResult UpdateWrappedOrder(WrappedOrderPatch input) => Ok(input);

    [HttpPatch("nested-map-orders")]
    public OkObjectResult UpdateMapOrder(MapOrderPatch input) => Ok(input);

    [HttpPatch("nested-patch-list-orders")]
    public OkObjectResult UpdatePatchListOrder(PatchListOrderPatch input) => Ok(input);

    internal sealed record AddressPatch(PatchField<string> City, PatchField<string?> Notes);

    internal sealed record UpdateOrderPatch(AddressPatch? Address, IReadOnlyList<AddressPatch>? Lines);

    internal sealed record WrappedOrderPatch(PatchField<AddressPatch> Address);

    internal sealed record MapOrderPatch(IReadOnlyDictionary<string, AddressPatch>? Addresses);

    internal sealed record PatchListOrderPatch(IReadOnlyList<PatchField<AddressPatch>>? Lines, IReadOnlyList<PatchField<string>>? Tags);
}
