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
            if (rule.PropertyName is { } name && ResolveTarget(schema, name) is var (owner, leaf, property))
            {
                Apply(owner, leaf, property, rule);
            }
        }
    }

    private static (OpenApiSchema Owner, string Leaf, IOpenApiSchema Property)? ResolveTarget(OpenApiSchema root, string path)
    {
        var segments = path.Split('.');
        var owner = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (owner.Properties is not { } current || !current.TryGetValue(segments[i], out var next) || UnwrapObject(next) is not { } nested)
                return null;
            owner = nested;
        }

        var leaf = segments[^1];
        return owner.Properties is { } properties && properties.TryGetValue(leaf, out var property) ? (owner, leaf, property) : null;
    }

    internal static OpenApiSchema? UnwrapObject(IOpenApiSchema schema) =>
        UnwrapObject(schema, new HashSet<IOpenApiSchema>(ReferenceEqualityComparer.Instance));

    private static OpenApiSchema? UnwrapObject(IOpenApiSchema schema, HashSet<IOpenApiSchema> visited) =>
        !visited.Add(schema) ? null : schema switch
        {
            OpenApiSchemaReference { Target: { } target } => UnwrapObject(target, visited),
            OpenApiSchema { Properties: not null } direct => direct,
            OpenApiSchema direct => (direct.AnyOf ?? direct.OneOf)?
                .Select(item => UnwrapObject(item, visited))
                .FirstOrDefault(item => item is not null),
            _ => null,
        };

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
        var (kind, elementType, elementInfo) = ContainerElement(propertyType, info);
        if (elementType is null)
            return;
        if (PatchFieldType.ValueType(elementType) is { } inner)
        {
            var unwrapped = await UnwrappedSchemaAsync(inner, FirstGenericArg(elementInfo), context, cancellationToken).ConfigureAwait(false);
            if (kind == ContainerKind.Sequence)
                container.Items = unwrapped;
            else
                container.AdditionalProperties = unwrapped;
            return;
        }

        var child = kind == ContainerKind.Sequence ? container.Items : container.AdditionalProperties;
        if (child is not null)
            await UnwrapContainerOptionalsAsync(child, elementType, elementInfo, context, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<OpenApiSchema> UnwrappedSchemaAsync(
        Type inner,
        NullabilityInfo? innerInfo,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var underlying = Nullable.GetUnderlyingType(inner);
        var targetType = underlying ?? inner;
        var replacement = await context.GetOrCreateSchemaAsync(targetType, null, cancellationToken).ConfigureAwait(false);
        await UnwrapContainerOptionalsAsync(replacement, targetType, innerInfo, context, cancellationToken).ConfigureAwait(false);
        var nullable = underlying is not null || innerInfo?.ReadState == NullabilityState.Nullable;
        return nullable ? MakeNullable(replacement) : replacement;
    }

    private static (ContainerKind Kind, Type? Element, NullabilityInfo? ElementInfo) ContainerElement(Type type, NullabilityInfo? info)
    {
        if (type.IsArray && type.GetElementType() is { } item)
            return (ContainerKind.Sequence, item, info?.ElementType);
        if (type == typeof(string))
            return default;
        if (FindInterface(type, typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>)) is { } dictionary)
            return (ContainerKind.Dictionary, dictionary.GetGenericArguments()[1], GenericArgInfo(type, info, 1, 2));
        if (FindInterface(type, typeof(IEnumerable<>)) is { } sequence)
            return (ContainerKind.Sequence, sequence.GetGenericArguments()[0], GenericArgInfo(type, info, 0, 1));
        return default;
    }

    private static Type? FindInterface(Type type, params Type[] definitions) =>
        type.IsInterface && type.IsGenericType && definitions.Contains(type.GetGenericTypeDefinition())
            ? type
            : type.GetInterfaces().FirstOrDefault(iface => iface.IsGenericType && definitions.Contains(iface.GetGenericTypeDefinition()));

    private static NullabilityInfo? GenericArgInfo(Type type, NullabilityInfo? info, int index, int expectedArity) =>
        type.IsGenericType && info is { GenericTypeArguments: var args } && args.Length == expectedArity ? args[index] : null;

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
        if (replacement.Enum is { Count: > 0 } || replacement.Type is null || replacement.Type.Value.HasFlag(JsonSchemaType.Object))
        {
            return new OpenApiSchema
            {
                AnyOf = [replacement, new OpenApiSchema { Type = JsonSchemaType.Null }],
            };
        }

        var copy = (OpenApiSchema)replacement.CreateShallowCopy();
        copy.Type = replacement.Type.Value | JsonSchemaType.Null;
        return copy;
    }

    private static void Apply(OpenApiSchema owner, string name, IOpenApiSchema property, IValidationRule rule)
    {
        var target = IsCollectionRule(rule) ? property.Items : property;
        foreach (var component in rule.Components)
        {
            var (required, bounded) = Effects(rule, component);
            if (required)
            {
                (owner.Required ??= new SortedSet<string>(StringComparer.Ordinal)).Add(name);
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
        var optional = IsPatchFieldExpression(rule.Expression?.Body);
        var required = !conditional && !optional && !IsCollectionRule(rule) && IsPresenceRule(component.Validator);
        return (required, !conditional || optional);
    }

    private static bool IsPatchFieldExpression(Expression? expression)
    {
        while (true)
        {
            if (expression is UnaryExpression { NodeType: ExpressionType.Convert } unary)
            {
                expression = unary.Operand;
                continue;
            }

            if (expression is not MemberExpression member)
                return false;
            if (PatchFieldType.IsPatchField(member.Member.DeclaringType))
                return true;
            expression = member.Expression;
        }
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
