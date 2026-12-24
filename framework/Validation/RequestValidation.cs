using FluentValidation;
using FluentValidation.Results;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.AspNetCore.Http.Metadata;
using System.Diagnostics.CodeAnalysis;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Runs request validators in the controller action scope.
/// Controller actions with unvalidated request models fail at startup.
/// </summary>
public static class RequestValidation
{
    private static readonly HashSet<Type> FrameworkTypes =
    [
        typeof(HttpContext), typeof(HttpRequest), typeof(HttpResponse), typeof(CancellationToken),
        typeof(ClaimsPrincipal), typeof(Stream), typeof(PipeReader), typeof(IFormFile), typeof(IFormFileCollection),
        typeof(IFormCollection), typeof(PageQuery), typeof(OffsetPageQuery),
    ];

    /// <summary>Registers the validator for one request type.</summary>
    public static IServiceCollection AddRequestValidator<
        TRequest, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TValidator>(this IServiceCollection services)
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
        var passed = new List<(IValidationLifecycle Lifecycle, object Value)>();
        MessageCatalog? messages = null;
        foreach (var (index, validatorType) in validators)
        {
            var value = argument(index);
            if (value is null)
            {
                continue;
            }

            messages ??= context.RequestServices.GetRequiredService<MessageCatalog>();
            var validator = (IValidator)context.RequestServices.GetRequiredService(validatorType);
            await ValidateOneAsync(validator, value, context, messages, context.RequestServices, failures, context.RequestAborted).ConfigureAwait(false);
            if (validator is IValidationLifecycle lifecycle)
            {
                passed.Add((lifecycle, value));
            }
        }

        if (failures.Count > 0)
        {
            throw HttpException.Validation(Errors(failures));
        }

        foreach (var (lifecycle, value) in passed)
        {
            await lifecycle.PassedValidationAsync(value, context, context.RequestAborted).ConfigureAwait(false);
        }
    }

    internal static async Task<IReadOnlyDictionary<string, string[]>> ValidateValueAsync(
        IValidator validator,
        object value,
        MessageCatalog messages,
        IServiceProvider? services,
        CancellationToken cancellationToken)
    {
        var failures = new List<ValidationFailure>();
        await ValidateOneAsync(validator, value, httpContext: null, messages, services, failures, cancellationToken).ConfigureAwait(false);
        if (failures.Count > 0)
        {
            return Errors(failures);
        }

        if (validator is IValidationLifecycle lifecycle)
        {
            await lifecycle.PassedValidationAsync(value, httpContext: null, cancellationToken).ConfigureAwait(false);
        }

        return new Dictionary<string, string[]>(StringComparer.Ordinal);
    }

    private static async Task ValidateOneAsync(
        IValidator validator,
        object value,
        HttpContext? httpContext,
        MessageCatalog messages,
        IServiceProvider? services,
        List<ValidationFailure> failures,
        CancellationToken cancellationToken)
    {
        var lifecycle = validator as IValidationLifecycle;
        if (lifecycle is not null)
        {
            if (!await lifecycle.AuthorizeAsync(value, httpContext, cancellationToken).ConfigureAwait(false))
            {
                throw HttpException.Forbidden(lifecycle.AuthorizationFailureMessage);
            }

            await lifecycle.PrepareAsync(value, cancellationToken).ConfigureAwait(false);
        }

        var stopOnFirst = lifecycle?.StopOnFirstFailure == true;
        using var catalogScope = ValidationSetup.UseCatalog(messages);
        using var serviceScope = ValidationSetup.UseServices(services ?? httpContext?.RequestServices);
        var result = await validator.ValidateAsync(new ValidationContext<object>(value), cancellationToken).ConfigureAwait(false);
        failures.AddRange(result.Errors);
        if (stopOnFirst && failures.Count > 0)
        {
            return;
        }

        PatchNullScanner.AddFailures(value, failures, messages, stopOnFirst);
        if (stopOnFirst && failures.Count > 0)
        {
            return;
        }

        if (lifecycle is not null)
        {
            await lifecycle.AfterAsync(value, new ValidationErrors(failures), cancellationToken).ConfigureAwait(false);
        }
    }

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
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(Uri)
        || type.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static, [typeof(string), type.MakeByRefType()]) is not null
        || type.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(IFormatProvider), type.MakeByRefType()]) is not null;
}
