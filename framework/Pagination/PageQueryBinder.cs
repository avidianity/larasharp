using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Larasharp.Framework.Pagination;

internal sealed class PageQueryBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        bindingContext.Result = ModelBindingResult.Success(PageQuery.Parse(bindingContext.HttpContext));
        return Task.CompletedTask;
    }
}
