using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Larasharp.Framework.Pagination;

internal sealed class PageQueryBinder : IModelBinder
{
    public async Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var page = await PageQuery.BindAsync(bindingContext.HttpContext).ConfigureAwait(false);
        bindingContext.Result = ModelBindingResult.Success(page);
    }
}
