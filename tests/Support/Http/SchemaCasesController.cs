using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Serialization;

namespace Larasharp.Tests.Support.Http;

[Route("v1/schema-cases")]
internal sealed class SchemaCasesController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPatch("enums")]
    public OkObjectResult Enums(EnumPatchInput input) => Ok(input);

    [HttpPatch("containers")]
    public OkObjectResult Containers(ContainerPatchInput input) => Ok(input);

    [HttpPost("dotted")]
    public OkObjectResult Dotted(DottedOrderInput input) => Ok(input);

    [HttpPatch("rules")]
    public OkObjectResult Rules(RuleShapeInput input) => Ok(input);

    [HttpPatch("extended")]
    public OkObjectResult Extended(ExtendedRulesInput input) => Ok(input);

    internal enum StatusKind
    {
        Active,
        Paused,
    }

    internal sealed record Box<T>(T Content);

    internal sealed record Pair<TLeft, TRight>(TLeft Left, TRight Right);

    internal sealed record EnumPatchInput(PatchField<StatusKind> Current, PatchField<StatusKind?> Next);

    internal sealed record ContainerPatchInput(
        Box<PatchField<string>>? Wrapped,
        Pair<string, PatchField<string>>? Pair,
        PatchField<IReadOnlyList<PatchField<string>>> PatchList,
        IReadOnlyList<IReadOnlyList<PatchField<string>>>? NestedList,
        IReadOnlyDictionary<string, PatchField<IReadOnlyList<PatchField<string>>>>? NestedMap,
        IEnumerable<PatchField<string>>? DirectSequence,
        IDictionary<string, PatchField<string>>? DirectMap);

    internal sealed record RuleShapeInput(
        string Email,
        decimal Amount,
        PatchField<int> Converted);

    internal sealed record ShippingAddress(string Street);

    internal sealed record BillingAddress(string Street);

    internal sealed record FallbackAddress(string Street);

    internal sealed record DottedOrderInput(
        ShippingAddress ShippingAddress,
        FallbackAddress? FallbackAddress,
        FallbackAddress? SecondaryFallback,
        PatchField<BillingAddress?> Billing,
        PatchField<int?> Priority);

    internal sealed record ExtendedRulesInput(
        string[] Tags,
        string[] ExactTags,
        string[] RangeTags,
        string Website,
        string TraceId,
        string SourceIpv4,
        string SourceIpv6,
        string Role,
        int Priority,
        string Code,
        PatchField<string> Label,
        [property: JsonPropertyName("x-api-key")] string ApiKey);
}
