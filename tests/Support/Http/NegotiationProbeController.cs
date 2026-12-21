using FluentValidation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1/negotiation")]
internal sealed class NegotiationProbeController : Larasharp.Framework.Http.Controllers.Controller
{
    private readonly SamplePayload sample = new("alpha", SampleKind.HighPriority, [new("x", 1), new("y", 2)]);

    public static ApplicationBuilderOptions Setup() => new()
    {
        Services = services =>
        {
            TestRoutes.Controllers(typeof(NegotiationProbeController))(services);
            services.AddTransient(_ => new NegotiationProbeController());
            services.AddRequestValidator(new InlineValidator<SamplePayload>());
            services.AddRequestValidator(new InlineValidator<SamplePatch>());
        },
    };

    [HttpGet("object")]
    public OkObjectResult GetObject() => Ok(sample);

    [HttpGet("typed")]
    public Microsoft.AspNetCore.Http.HttpResults.Ok<SamplePayload> GetTyped() => TypedResults.Ok(sample);

    [HttpGet("binary")]
    public FileContentResult GetBinary() => File([1, 2, 3, 4], "application/octet-stream");

    [HttpPost("create")]
    public OkObjectResult Create(SamplePayload input) => Ok(input);

    [HttpPatch("patch")]
    public OkObjectResult Patch(SamplePatch input) => Ok(input);

    internal enum SampleKind
    {
        Normal,
        HighPriority,
    }

    internal sealed record SampleItem(string Code, int Count);

    internal sealed record SamplePayload(string DisplayName, SampleKind Kind, IReadOnlyList<SampleItem> Items);

    internal sealed record SamplePatch(PatchField<string> DisplayName, PatchField<string?> Notes, PatchField<int> Count);
}
