using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1/laravel-schema-cases")]
internal sealed class LaravelSchemaController : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpPatch("rules")]
    public OkObjectResult Rules(LaravelRulesInput input) => Ok(input);

    internal enum LaravelStatus
    {
        InProgress,
        PendingReview,
    }

    internal sealed record LaravelLineItem(string Sku, int Quantity);

    internal sealed record LaravelRulesInput(
        string Email,
        string Name,
        int Count,
        double Score,
        string[] Tags,
        LaravelLineItem[] Items,
        string Code,
        string Role,
        string Status,
        PatchField<string> Note);
}
