using Larasharp.Framework.Validation;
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
        ApplyValidatorRules(schema, validator);
    }

    internal static void ApplyValidatorRules(OpenApiSchema schema, IValidator validator) =>
        ApplyValidatorRules(schema, validator, new HashSet<IValidator>(ReferenceEqualityComparer.Instance));

    private static void ApplyValidatorRules(OpenApiSchema schema, IValidator validator, HashSet<IValidator> visited)
    {
        if (!visited.Add(validator)) return;
        schema.AdditionalPropertiesAllowed = false;
        schema.Required = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rule in validator.CreateDescriptor().Rules)
        {
            if (rule.PropertyName is { } name && ResolveTarget(schema, name) is var (owner, leaf, property))
                Apply(owner, leaf, property, rule, visited);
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

    private static void Apply(OpenApiSchema owner, string name, IOpenApiSchema property, IValidationRule rule, HashSet<IValidator> visited)
    {
        var isCollection = IsCollectionRule(rule);
        OpenApiSchema? target = null;
        foreach (var component in rule.Components)
        {
            var (required, bounded) = Effects(rule, component);
            if (required)
                (owner.Required ??= new SortedSet<string>(StringComparer.Ordinal)).Add(name);
            if (!bounded)
                continue;
            target ??= ResolveBoundTarget(owner, name, property, isCollection);
            if (target is null)
                continue;
            if (component.Validator is IChildValidatorAdaptor adaptor && ValidationSchemaBounds.TryGetChildValidator(adaptor) is { } child)
                ApplyValidatorRules(target, child, visited);
            else
                ValidationSchemaBounds.Apply(target, component.Validator);
        }
    }

    private static OpenApiSchema? ResolveBoundTarget(OpenApiSchema owner, string name, IOpenApiSchema property, bool isCollection)
    {
        var resolved = ResolveMutableSchema(property, replacement => owner.Properties![name] = replacement);
        if (!isCollection)
            return resolved;

        if (resolved?.Items is not { } items)
            return null;

        return ResolveMutableSchema(items, replacement => resolved.Items = replacement);
    }

    private static OpenApiSchema? ResolveMutableSchema(IOpenApiSchema schema, Action<IOpenApiSchema> replace)
    {
        var visited = new HashSet<IOpenApiSchema>(ReferenceEqualityComparer.Instance);
        var current = schema;
        var currentReplace = replace;
        while (visited.Add(current))
        {
            if (current is OpenApiSchemaReference { Target: OpenApiSchema target })
            {
                var copy = (OpenApiSchema)target.CreateShallowCopy();
                currentReplace(copy);
                return copy;
            }

            if (current is not OpenApiSchema direct)
                return null;

            var union = direct.AnyOf ?? direct.OneOf;
            if (union is null || union.Count == 0)
                return direct;

            if (!TrySingleNonNullBranch(union, out var index, out var branch))
                return direct;

            current = branch;
            var targetList = union;
            var targetIndex = index;
            currentReplace = replacement => targetList[targetIndex] = replacement;
        }

        return null;
    }

    private static bool TrySingleNonNullBranch(IList<IOpenApiSchema> branches, out int index, out IOpenApiSchema branch)
    {
        index = -1;
        branch = null!;
        for (var i = 0; i < branches.Count; i++)
        {
            if (branches[i] is OpenApiSchema { Type: JsonSchemaType.Null })
                continue;
            if (index >= 0)
                return false;
            index = i;
            branch = branches[i];
        }
        return index >= 0;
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

    private static bool IsCollectionRule(IValidationRule rule) =>
        rule.GetType().GetInterfaces().Any(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ICollectionRule<,>));
}
