using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Larasharp.Framework.Pagination;

internal sealed class OffsetPageQueryBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        bindingContext.Result = ModelBindingResult.Success(OffsetPageQuery.Parse(bindingContext.HttpContext));
        return Task.CompletedTask;
    }
}
