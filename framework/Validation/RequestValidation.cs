using Larasharp.Framework.Http.Exceptions;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http.Metadata;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Runs each endpoint input's FluentValidation validator before the handler.
/// An endpoint that takes a body or <c>[AsParameters]</c> input without a registered validator fails at startup.
/// </summary>
public static class RequestValidation
{
    private static readonly HashSet<Type> FrameworkTypes =
    [
        typeof(HttpContext), typeof(HttpRequest), typeof(HttpResponse), typeof(CancellationToken),
        typeof(ClaimsPrincipal), typeof(Stream), typeof(PipeReader), typeof(IFormFile), typeof(IFormFileCollection),
        typeof(IFormCollection),
    ];

    /// <summary>Registers the validator for one request type.</summary>
    public static IServiceCollection AddRequestValidator<TRequest, TValidator>(this IServiceCollection services)
        where TValidator : class, IValidator<TRequest> =>
        services.AddScoped<IValidator<TRequest>, TValidator>()
            .AddScoped<IValidator>(provider => provider.GetRequiredService<IValidator<TRequest>>());

    /// <summary>Registers a validator instance for one request type.</summary>
    public static IServiceCollection AddRequestValidator<TRequest>(this IServiceCollection services, IValidator<TRequest> validator) =>
        services.AddSingleton(validator).AddSingleton<IValidator>(validator);

    /// <summary>Adds validation to every endpoint in the group.</summary>
    public static TBuilder ValidateRequests<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilterFactory(static (context, next) =>
        {
            var validators = Validators(context.MethodInfo, context.ApplicationServices);
            return validators.Count == 0 ? next : invocation => ValidateAsync(invocation, validators, next);
        });

    /// <summary>Validates one value and throws a 422 error with every failure.</summary>
    internal static async Task ValidateAsync(IValidator validator, object value, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(new ValidationContext<object>(value), cancellationToken).ConfigureAwait(false);
        if (!result.IsValid)
        {
            throw HttpException.Validation(Errors(result.Errors));
        }
    }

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

    private static async ValueTask<object?> ValidateAsync(
        EndpointFilterInvocationContext invocation,
        List<(int Index, Type ValidatorType)> validators,
        EndpointFilterDelegate next)
    {
        await ValidateAsync(validators, index => invocation.Arguments[index], invocation.HttpContext).ConfigureAwait(false);
        return await next(invocation).ConfigureAwait(false);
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
        }

        if (failures.Count > 0)
        {
            throw HttpException.Validation(Errors(failures));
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
        type.IsPrimitive || type.IsEnum || type == typeof(string)
        || type.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static, [typeof(string), type.MakeByRefType()]) is not null
        || type.GetMethod("BindAsync", BindingFlags.Public | BindingFlags.Static) is not null;
}
