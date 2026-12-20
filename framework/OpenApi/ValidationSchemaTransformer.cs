using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using FluentValidation;
using FluentValidation.Internal;
using FluentValidation.Validators;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Larasharp.Framework.OpenApi;

/// <summary>
/// Writes each request validator's rules into the contract: <c>required</c>, lengths, ranges, patterns and item caps.
/// Only unconditional rules mark a field required, so the validator alone decides <c>required</c>.
/// Bounds come from unconditional rules and from rules on <see cref="PatchField{T}"/> fields, whose only condition is presence.
/// Request schemas also reject unknown fields.
/// </summary>
internal sealed class ValidationSchemaTransformer : IOpenApiSchemaTransformer
{
    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        await UnwrapOptionalsAsync(schema, context, cancellationToken).ConfigureAwait(false);
        var type = context.JsonTypeInfo.Type;
        var contract = typeof(IValidator<>).MakeGenericType(type);
        if (!context.ApplicationServices.GetRequiredService<IServiceProviderIsService>().IsService(contract))
            return;

        var scope = context.ApplicationServices.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        var validator = (IValidator)scope.ServiceProvider.GetRequiredService(contract);

        schema.AdditionalPropertiesAllowed = false;
        schema.Required = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rule in validator.CreateDescriptor().Rules)
        {
            if (rule.PropertyName is { } name && schema.Properties?.TryGetValue(name, out var property) == true)
            {
                Apply(schema, name, property, rule);
            }
        }
    }

    private static async Task UnwrapOptionalsAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (schema.Properties is not { } properties)
            return;
        var nullability = new NullabilityInfoContext();
        foreach (var property in context.JsonTypeInfo.Properties)
        {
            if (!properties.TryGetValue(property.Name, out var current))
                continue;
            var info = property.AttributeProvider is PropertyInfo member ? nullability.Create(member) : null;
            if (PatchFieldType.ValueType(property.PropertyType) is { } inner)
            {
                properties[property.Name] = await UnwrappedSchemaAsync(inner, FirstGenericArg(info), context, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await UnwrapContainerOptionalsAsync(current, property.PropertyType, info, context, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task UnwrapContainerOptionalsAsync(
        IOpenApiSchema current,
        Type propertyType,
        NullabilityInfo? info,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (current is not OpenApiSchema container)
            return;
        var (kind, elementType, elementInfo) = ContainerPatchElement(propertyType, info);
        if (elementType is null)
            return;
        var unwrapped = await UnwrappedSchemaAsync(elementType, FirstGenericArg(elementInfo), context, cancellationToken).ConfigureAwait(false);
        if (kind == ContainerKind.Sequence)
            container.Items = unwrapped;
        else
            container.AdditionalProperties = unwrapped;
    }

    private static async Task<OpenApiSchema> UnwrappedSchemaAsync(
        Type inner,
        NullabilityInfo? innerInfo,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var replacement = await context.GetOrCreateSchemaAsync(inner, null, cancellationToken).ConfigureAwait(false);
        var nullable = Nullable.GetUnderlyingType(inner) is not null || innerInfo?.ReadState == NullabilityState.Nullable;
        return nullable ? MakeNullable(replacement) : replacement;
    }

    private static (ContainerKind Kind, Type? Inner, NullabilityInfo? PatchInfo) ContainerPatchElement(Type type, NullabilityInfo? info)
    {
        if (type.IsArray)
        {
            var inner = type.GetElementType() is { } item ? PatchFieldType.ValueType(item) : null;
            return inner is null ? default : (ContainerKind.Sequence, inner, info?.ElementType);
        }

        return type.IsGenericType ? GenericPatchElement(type.GetGenericArguments(), info) : default;
    }

    private static (ContainerKind Kind, Type? Inner, NullabilityInfo? PatchInfo) GenericPatchElement(Type[] args, NullabilityInfo? info)
    {
        var (kind, index) = args.Length switch
        {
            1 => (ContainerKind.Sequence, 0),
            2 => (ContainerKind.Dictionary, 1),
            _ => (ContainerKind.None, -1),
        };
        if (index < 0 || PatchFieldType.ValueType(args[index]) is not { } inner)
            return default;
        var patchInfo = info is { GenericTypeArguments: var genericArgs } && genericArgs.Length == args.Length ? genericArgs[index] : null;
        return (kind, inner, patchInfo);
    }

    private static NullabilityInfo? FirstGenericArg(NullabilityInfo? info) =>
        info is { GenericTypeArguments.Length: > 0 } ? info.GenericTypeArguments[0] : null;

    private enum ContainerKind
    {
        None,
        Sequence,
        Dictionary,
    }

    private static OpenApiSchema MakeNullable(OpenApiSchema replacement)
    {
        if (replacement.Type is { } type)
        {
            replacement.Type = type | JsonSchemaType.Null;
            return replacement;
        }

        return new OpenApiSchema
        {
            AnyOf = [replacement, new OpenApiSchema { Type = JsonSchemaType.Null }],
        };
    }

    private static void Apply(OpenApiSchema owner, string name, IOpenApiSchema property, IValidationRule rule)
    {
        var target = IsCollectionRule(rule) ? property.Items : property;
        foreach (var component in rule.Components)
        {
            var (required, bounded) = Effects(rule, component);
            if (required)
            {
                owner.Required!.Add(name);
            }

            if (bounded && target is OpenApiSchema schema)
            {
                Bound(schema, component.Validator);
            }
        }
    }

    /// <summary>Decides whether a rule component marks its field required and whether it adds a bound.</summary>
    private static (bool Required, bool Bounded) Effects(IValidationRule rule, IRuleComponent component)
    {
        var conditional = rule.HasCondition || rule.HasAsyncCondition || component.HasCondition || component.HasAsyncCondition;
        var optional = rule.Expression?.Body is MemberExpression { Member.DeclaringType: var declaring } && PatchFieldType.IsPatchField(declaring);
        var required = !conditional && !optional && !IsCollectionRule(rule) && IsPresenceRule(component.Validator);
        return (required, !conditional || optional);
    }

    private static bool IsPresenceRule(IPropertyValidator validator) => validator is INotNullValidator or INotEmptyValidator;

    private static void Bound(OpenApiSchema schema, IPropertyValidator validator)
    {
        switch (validator)
        {
            case IBetweenValidator between when Numeric(schema):
                Range(schema, between.From, between.To, exclusive: validator is not IInclusiveBetweenValidator);
                break;
            case IComparisonValidator { ValueToCompare: { } value } comparison when Numeric(schema):
                Compare(schema, comparison.Comparison, Number(value));
                break;
            default:
                BoundText(schema, validator);
                break;
        }
    }

    private static void BoundText(OpenApiSchema schema, IPropertyValidator validator)
    {
        switch (validator)
        {
            case ILengthValidator length:
                BoundLength(schema, length);
                break;
            case INotEmptyValidator when schema.Type?.HasFlag(JsonSchemaType.String) == true:
                schema.MinLength ??= 1;
                break;
            case IMaxItemsValidator items:
                schema.MaxItems = Math.Min(schema.MaxItems ?? int.MaxValue, items.Max);
                break;
            case IRegularExpressionValidator pattern:
                schema.Pattern = pattern.Expression;
                break;
            case IEmailValidator:
                schema.Format = "email";
                break;
        }
    }

    private static void BoundLength(OpenApiSchema schema, ILengthValidator length)
    {
        if (length.Max >= 0)
            schema.MaxLength = Math.Min(schema.MaxLength ?? int.MaxValue, length.Max);
        if (length.Min > 0)
            schema.MinLength = Math.Max(schema.MinLength ?? 0, length.Min);
    }

    private static bool Numeric(OpenApiSchema schema) =>
        (schema.Type.GetValueOrDefault() & (JsonSchemaType.Number | JsonSchemaType.Integer)) != 0;

    private static void Range(OpenApiSchema schema, object from, object to, bool exclusive)
    {
        Compare(schema, exclusive ? Comparison.GreaterThan : Comparison.GreaterThanOrEqual, Number(from));
        Compare(schema, exclusive ? Comparison.LessThan : Comparison.LessThanOrEqual, Number(to));
    }

    private static void Compare(OpenApiSchema schema, Comparison comparison, string value)
    {
        var exclusive = comparison is Comparison.GreaterThan or Comparison.LessThan;
        var bounds = BoundValues(value, exclusive);
        if (comparison is Comparison.GreaterThan or Comparison.GreaterThanOrEqual
            && Tighter(value, schema.ExclusiveMinimum ?? schema.Minimum, true, exclusive))
            (schema.Minimum, schema.ExclusiveMinimum) = bounds;
        if (comparison is Comparison.LessThan or Comparison.LessThanOrEqual
            && Tighter(value, schema.ExclusiveMaximum ?? schema.Maximum, false, exclusive))
            (schema.Maximum, schema.ExclusiveMaximum) = bounds;
    }

    private static (string? Inclusive, string? Exclusive) BoundValues(string value, bool exclusive) =>
        exclusive ? (null, value) : (value, null);

    private static bool Tighter(string value, string? current, bool lower, bool exclusive)
    {
        if (current is null)
            return true;
        var culture = CultureInfo.InvariantCulture;
        var order = double.Parse(value, culture).CompareTo(double.Parse(current, culture));
        if (order == 0 && decimal.TryParse(value, NumberStyles.Float, culture, out var next)
            && decimal.TryParse(current, NumberStyles.Float, culture, out var previous))
            order = next.CompareTo(previous);
        return order == 0 ? exclusive : lower == (order > 0);
    }

    private static string Number(object value) => Convert.ToString(value, CultureInfo.InvariantCulture)!;

    private static bool IsCollectionRule(IValidationRule rule) =>
        rule.GetType().GetInterfaces().Any(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ICollectionRule<,>));
}
