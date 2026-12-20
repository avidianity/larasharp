using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Pagination;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http.Metadata;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Runs request validators in the controller action scope.
/// Controller actions with unvalidated request models fail at startup.
/// </summary>
public static class RequestValidation
{
    private static readonly ConcurrentDictionary<Type, NonNullPatch[]> NonNullPatches = new();

    private static readonly HashSet<Type> FrameworkTypes =
    [
        typeof(HttpContext), typeof(HttpRequest), typeof(HttpResponse), typeof(CancellationToken),
        typeof(ClaimsPrincipal), typeof(Stream), typeof(PipeReader), typeof(IFormFile), typeof(IFormFileCollection),
        typeof(IFormCollection), typeof(PageQuery),
    ];

    /// <summary>Registers the validator for one request type.</summary>
    public static IServiceCollection AddRequestValidator<TRequest, TValidator>(this IServiceCollection services)
        where TValidator : class, IValidator<TRequest> =>
        services.AddScoped<IValidator<TRequest>, TValidator>()
            .AddScoped<IValidator>(provider => provider.GetRequiredService<IValidator<TRequest>>());

    /// <summary>Registers a validator instance for one request type.</summary>
    public static IServiceCollection AddRequestValidator<TRequest>(this IServiceCollection services, IValidator<TRequest> validator) =>
        services.AddSingleton(validator).AddSingleton<IValidator>(validator);

    internal static List<(int Index, Type ValidatorType)> Validators(MethodInfo method, IServiceProvider services)
    {
        var isService = services.GetRequiredService<IServiceProviderIsService>();
        var validators = new List<(int, Type)>();
        foreach (var parameter in method.GetParameters().Where(parameter => NeedsValidator(parameter, isService)))
        {
            var type = typeof(IValidator<>).MakeGenericType(parameter.ParameterType);
            if (!isService.IsService(type))
                throw new InvalidOperationException(
                    $"The endpoint {method.Name} takes {parameter.ParameterType.Name} without a registered validator.");
            validators.Add((parameter.Position, type));
        }

        return validators;
    }

    internal static async Task ValidateAsync(
        List<(int Index, Type ValidatorType)> validators,
        Func<int, object?> argument,
        HttpContext context)
    {
        var failures = new List<ValidationFailure>();
        foreach (var (index, validatorType) in validators)
        {
            var value = argument(index);
            if (value is null)
            {
                continue;
            }

            var validator = (IValidator)context.RequestServices.GetRequiredService(validatorType);
            var result = await validator.ValidateAsync(new ValidationContext<object>(value), context.RequestAborted)
                .ConfigureAwait(false);
            failures.AddRange(result.Errors);
            AddNonNullPatchFailures(value, failures, context.RequestServices.GetRequiredService<MessageCatalog>());
        }

        if (failures.Count > 0)
        {
            throw HttpException.Validation(Errors(failures));
        }
    }

    private static void AddNonNullPatchFailures(object value, List<ValidationFailure> failures, MessageCatalog messages)
    {
        var patches = NonNullPatches.GetOrAdd(value.GetType(), FindNonNullPatches);
        if (patches.Length == 0)
            return;

        var existing = failures.Select(failure => ErrorTranslation.FieldKey(failure.PropertyName)).ToHashSet(StringComparer.Ordinal);
        foreach (var patch in patches)
        {
            if (existing.Contains(patch.Field) || patch.Property.GetValue(value) is not { } field)
                continue;
            if ((bool)patch.IsSet.GetValue(field)! && patch.Value.GetValue(field) is null)
            {
                var message = messages.Format("http-validation.NotNullValidator", ("PropertyName", patch.Field.Replace('_', ' ')));
                failures.Add(new ValidationFailure(patch.Field, message));
            }
        }
    }

    private static NonNullPatch[] FindNonNullPatches(Type type)
    {
        var nullability = new NullabilityInfoContext();
        var results = new List<NonNullPatch>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!PatchFieldType.IsPatchField(property.PropertyType))
                continue;
            var args = nullability.Create(property).GenericTypeArguments;
            if (args.Length > 0 && args[0].ReadState == NullabilityState.NotNull)
            {
                results.Add(new NonNullPatch(
                    property,
                    JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name),
                    property.PropertyType.GetProperty(nameof(PatchField<object>.IsSet))!,
                    property.PropertyType.GetProperty(nameof(PatchField<object>.Value))!));
            }
        }

        return [.. results];
    }

    private sealed record NonNullPatch(PropertyInfo Property, string Field, PropertyInfo IsSet, PropertyInfo Value);

    private static Dictionary<string, string[]> Errors(IEnumerable<ValidationFailure> failures) =>
        failures
            .GroupBy(failure => ErrorTranslation.FieldKey(failure.PropertyName), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorMessage).ToArray(), StringComparer.Ordinal);

    private static bool NeedsValidator(ParameterInfo parameter, IServiceProviderIsService isService)
    {
        var type = parameter.ParameterType;
        return !FrameworkTypes.Contains(type)
            && !isService.IsService(type)
            && parameter.GetCustomAttributes().All(attribute => attribute is not IFromServiceMetadata)
            && !IsSimple(Nullable.GetUnderlyingType(type) ?? type);
    }

    private static bool IsSimple(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string)
        || type.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static, [typeof(string), type.MakeByRefType()]) is not null;
}
