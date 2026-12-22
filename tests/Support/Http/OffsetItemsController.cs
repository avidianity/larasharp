using Larasharp.Framework.Pagination;
using Microsoft.AspNetCore.Mvc;

namespace Larasharp.Tests.Support.Http;

[Route("v1/test-offset-items")]
internal sealed class OffsetItemsController : Larasharp.Framework.Http.Controllers.Controller
{
    private static readonly int[] Items = [1, 2, 3, 4, 5];

    [HttpGet]
    public ActionResult<OffsetPage<int>> Index(OffsetPageQuery query) =>
        Ok(PageFactory.OffsetOf(Items, query));

    [HttpGet("simple")]
    public ActionResult<SimplePage<int>> Simple(OffsetPageQuery query) =>
        Ok(PageFactory.SimpleOf(Items, query));
}
