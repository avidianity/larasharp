using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Pagination;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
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
    private static readonly ConcurrentDictionary<Type, PatchMember[]> PatchMembers = new();
    private static readonly ConcurrentDictionary<Type, PatchAccessor> PatchAccessors = new();

    private static readonly HashSet<Type> LeafTypes =
    [
        typeof(string), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset),
        typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Guid),
        typeof(Uri), typeof(byte[]),
    ];

    private static readonly HashSet<Type> FrameworkTypes =
    [
        typeof(HttpContext), typeof(HttpRequest), typeof(HttpResponse), typeof(CancellationToken),
        typeof(ClaimsPrincipal), typeof(Stream), typeof(PipeReader), typeof(IFormFile), typeof(IFormFileCollection),
        typeof(IFormCollection), typeof(PageQuery), typeof(OffsetPageQuery),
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
        var existing = failures.Select(failure => ErrorTranslation.FieldKey(failure.PropertyName)).ToHashSet(StringComparer.Ordinal);
        var context = new PatchScan(existing, new HashSet<object>(ReferenceEqualityComparer.Instance), failures, messages);
        ScanValue(value, string.Empty, string.Empty, null, context);
    }

    private static void ScanValue(object value, string path, string label, NullabilityInfo? nullability, PatchScan context)
    {
        var type = value.GetType();
        if (PatchFieldType.IsPatchField(type))
        {
            ScanPatch(value, type, path, label, nullability, context);
            return;
        }
        if (IsLeaf(type) || (!type.IsValueType && !context.Visited.Add(value)))
            return;
        if (value is IDictionary map)
        {
            ScanDictionary(map, path, nullability, context);
            return;
        }
        if (value is IEnumerable items)
        {
            ScanSequence(items, path, label, nullability, context);
            return;
        }
        foreach (var member in PatchMembers.GetOrAdd(type, BuildPatchMembers))
        {
            if (member.Property.GetValue(value) is { } raw)
                ScanValue(raw, JoinPath(path, member.Field), member.Field, member.Nullability, context);
        }
    }

    private static void ScanPatch(
        object value, Type type, string path, string label, NullabilityInfo? nullability, PatchScan context)
    {
        var accessor = PatchAccessors.GetOrAdd(type, BuildPatchAccessor);
        if (!(bool)accessor.IsSet.GetValue(value)!)
            return;

        var inner = accessor.Value.GetValue(value);
        var innerNullability = InnerNullability(nullability);
        if (inner is not null)
        {
            ScanValue(inner, path, label, innerNullability, context);
            return;
        }

        if (innerNullability is { ReadState: NullabilityState.NotNull } && context.Existing.Add(path))
        {
            var message = context.Messages.Format("http-validation.NotNullValidator", ("PropertyName", label.Replace('_', ' ')));
            context.Failures.Add(new ValidationFailure(path, message));
        }
    }

    private static void ScanDictionary(IDictionary map, string prefix, NullabilityInfo? nullability, PatchScan context)
    {
        var valueInfo = GenericArg(nullability, 1);
        foreach (DictionaryEntry entry in map)
        {
            var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!;
            if (entry.Value is not null)
                ScanValue(entry.Value, JoinPath(prefix, key), key, valueInfo, context);
        }
    }

    private static void ScanSequence(IEnumerable items, string prefix, string label, NullabilityInfo? nullability, PatchScan context)
    {
        var elementInfo = nullability is null ? null : nullability.ElementType ?? GenericArg(nullability, 0);
        var index = 0;
        foreach (var item in items)
        {
            if (item is not null)
                ScanValue(item, JoinPath(prefix, index.ToString(CultureInfo.InvariantCulture)), label, elementInfo, context);
            index++;
        }
    }

    private static NullabilityInfo? InnerNullability(NullabilityInfo? nullability) => GenericArg(nullability, 0);

    private static NullabilityInfo? GenericArg(NullabilityInfo? nullability, int index) =>
        nullability is { GenericTypeArguments: var args } && index < args.Length ? args[index] : null;

    private static PatchAccessor BuildPatchAccessor(Type type) => new(
        type.GetProperty(nameof(PatchField<object>.IsSet))!,
        type.GetProperty(nameof(PatchField<object>.Value))!);

    private static PatchMember[] BuildPatchMembers(Type type)
    {
        var nullability = new NullabilityInfoContext();
        var results = new List<PatchMember>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
                continue;
            if (BuildPatchMember(property, nullability) is { } member)
                results.Add(member);
        }

        return [.. results];
    }

    private static PatchMember? BuildPatchMember(PropertyInfo property, NullabilityInfoContext nullability)
    {
        var propertyType = property.PropertyType;
        if (!PatchFieldType.IsPatchField(propertyType) && IsLeaf(propertyType))
            return null;
        var field = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);
        return new PatchMember(property, field, nullability.Create(property));
    }

    private static string JoinPath(string prefix, string segment) =>
        prefix.Length == 0 ? segment : prefix + "." + segment;

    private static bool IsLeaf(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsPrimitive || underlying.IsEnum || LeafTypes.Contains(underlying);
    }

    private readonly record struct PatchScan(
        HashSet<string> Existing,
        HashSet<object> Visited,
        List<ValidationFailure> Failures,
        MessageCatalog Messages);

    private sealed record PatchMember(PropertyInfo Property, string Field, NullabilityInfo Nullability);

    private sealed record PatchAccessor(PropertyInfo IsSet, PropertyInfo Value);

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
