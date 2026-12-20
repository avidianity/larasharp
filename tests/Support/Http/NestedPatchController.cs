using FluentValidation;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1")]
internal sealed class NestedPatchController : Larasharp.Framework.Http.Controllers.Controller
{
    public static ApplicationBuilderOptions Setup() => new()
    {
        Services = services =>
        {
            TestRoutes.Controllers(typeof(NestedPatchController))(services);
            services.AddTransient(_ => new NestedPatchController());
            services.AddRequestValidator(new InlineValidator<UpdateOrderPatch>());
            services.AddRequestValidator(new InlineValidator<WrappedOrderPatch>());
            services.AddRequestValidator(new InlineValidator<MapOrderPatch>());
            services.AddRequestValidator(new InlineValidator<PatchListOrderPatch>());
        },
    };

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

    internal sealed record PatchListOrderPatch(
        IReadOnlyList<PatchField<AddressPatch>>? Lines,
        IReadOnlyList<PatchField<string>>? Tags,
        PatchField<string>[]? Codes = null,
        IReadOnlyDictionary<string, PatchField<string>>? Metadata = null);
}
