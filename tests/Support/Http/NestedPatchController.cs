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

    internal sealed record AddressPatch(PatchField<string> City, PatchField<string?> Notes);

    internal sealed record UpdateOrderPatch(AddressPatch? Address, IReadOnlyList<AddressPatch>? Lines);

    internal sealed record WrappedOrderPatch(PatchField<AddressPatch> Address);
}
