using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Larasharp.Framework.Validation;

internal sealed class ControllerValidation(IServiceProvider services) : IActionModelConvention
{
    public void Apply(ActionModel action)
    {
        var validators = RequestValidation.Validators(action.ActionMethod, services);
        if (validators.Count > 0)
        {
            action.Filters.Add(new Filter(action.Parameters.Select(parameter => parameter.ParameterName).ToArray(), validators));
        }
    }

    public static IActionResult Invalid(ActionContext context)
    {
        var messages = context.HttpContext.RequestServices.GetRequiredService<MessageCatalog>();
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (key, entry) in context.ModelState)
        {
            if (entry is null || entry.Errors.Count == 0)
                continue;
            if (entry.Errors[0].Exception is JsonException json)
                throw ErrorTranslation.Json(json, messages);

            var keyPath = ErrorTranslation.FieldKey(key);
            var field = keyPath.Length == 0
                ? string.Empty
                : string.Join('.', keyPath.Split('.').Select(JsonNamingPolicy.SnakeCaseLower.ConvertName));
            if (field.Length == 0)
                errors["body"] = [messages.Get(ErrorTranslation.InvalidJsonKey)];
            else
                errors[field] = [messages.Format(ErrorTranslation.InvalidTypeKey, ("PropertyName", field))];
        }

        throw HttpException.Validation(errors);
    }

    private sealed class Filter(string[] names, List<(int Index, Type ValidatorType)> validators) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            await RequestValidation.ValidateAsync(validators,
                index => context.ActionArguments.TryGetValue(names[index], out var value) ? value : null,
                context.HttpContext).ConfigureAwait(false);
            await next().ConfigureAwait(false);
        }
    }
}
