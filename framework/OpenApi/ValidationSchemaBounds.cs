using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.OpenApi;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>Applies FluentValidation and Larasharp rule constraints to an <see cref="OpenApiSchema"/>.</summary>
internal static class ValidationSchemaBounds
{
    public static void Apply(OpenApiSchema schema, IPropertyValidator validator)
    {
        if (validator is IPreflightInspectable { AppliesUnconditionallyToItems: true } inspectable)
        {
            ApplyNestedItemRules(schema, inspectable);
            return;
        }

        if (validator is IBetweenValidator between && Numeric(schema))
        {
            Range(schema, between.From, between.To, exclusive: validator is not IInclusiveBetweenValidator);
            return;
        }

        if (validator is IComparisonValidator { ValueToCompare: { } value } comparison && Numeric(schema))
        {
            Compare(schema, comparison.Comparison, Number(value));
            return;
        }

        if (validator is IMultipleOfValidator multipleOf && Numeric(schema))
        {
            schema.MultipleOf = multipleOf.Factor;
            return;
        }

        ApplyCollection(schema, validator);
        ApplyText(schema, validator);
    }

    public static IValidator? TryGetChildValidator(IChildValidatorAdaptor adaptor) =>
        adaptor.GetType().GetField("_validator", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(adaptor) as IValidator;

    private static void ApplyNestedItemRules(OpenApiSchema schema, IPreflightInspectable inspectable)
    {
        foreach (var nested in inspectable.GetNestedValidators())
        {
            foreach (var rule in nested.CreateDescriptor().Rules)
            {
                if (rule.HasCondition || rule.HasAsyncCondition)
                    continue;
                foreach (var component in rule.Components)
                {
                    if (!component.HasCondition && !component.HasAsyncCondition)
                        Apply(schema, component.Validator);
                }
            }
        }
    }

    private static void ApplyCollection(OpenApiSchema schema, IPropertyValidator validator)
    {
        if (validator is IMaxItemsValidator maxItems)
            schema.MaxItems = Math.Min(schema.MaxItems ?? int.MaxValue, maxItems.Max);
        if (validator is IMinItemsValidator minItems)
            schema.MinItems = Math.Max(schema.MinItems ?? 0, minItems.Min);
        if (validator is IUniqueItemsValidator)
            schema.UniqueItems = true;
    }

    private static void ApplyText(OpenApiSchema schema, IPropertyValidator validator)
    {
        if (ApplyFormatAndPattern(schema, validator))
            return;

        switch (validator)
        {
            case ILengthValidator length:
                BoundLength(schema, length);
                break;
            case IMinLengthValidator { MinLength: > 0 } minLength:
                schema.MinLength = Math.Max(schema.MinLength ?? 0, minLength.MinLength);
                break;
            case INotEmptyValidator:
                BoundNotEmpty(schema);
                break;
            case IAllowedValuesValidator allowed:
                BoundAllowedValues(schema, allowed.AllowedValues);
                break;
        }
    }

    private static bool ApplyFormatAndPattern(OpenApiSchema schema, IPropertyValidator validator)
    {
        switch (validator)
        {
            case IRegularExpressionValidator pattern:
                BoundPattern(schema, pattern.Expression);
                return true;
            case IEmailValidator:
                schema.Format = "email";
                return true;
            case IFormatValidator { Format.Length: > 0 } format:
                schema.Format = format.Format;
                return true;
            case { Name: "UlidValidator" }:
                schema.MinLength = Math.Max(schema.MinLength ?? 0, UlidSchemaTransformer.FixedLength);
                schema.MaxLength = Math.Min(schema.MaxLength ?? int.MaxValue, UlidSchemaTransformer.FixedLength);
                BoundPattern(schema, UlidSchemaTransformer.Pattern);
                return true;
            default:
                return false;
        }
    }

    private static void BoundNotEmpty(OpenApiSchema schema)
    {
        if (schema.Type?.HasFlag(JsonSchemaType.String) == true)
            schema.MinLength ??= 1;
        if (schema.Type?.HasFlag(JsonSchemaType.Array) == true)
            schema.MinItems = Math.Max(schema.MinItems ?? 0, 1);
    }

    private static void BoundPattern(OpenApiSchema schema, string expression)
    {
        if (string.IsNullOrEmpty(expression))
        {
            return;
        }

        if (schema.Pattern is null)
        {
            schema.Pattern = expression;
            return;
        }

        if (schema.Pattern != expression)
        {
            (schema.AllOf ??= []).Add(new OpenApiSchema { Pattern = expression });
        }
    }

    private static void BoundAllowedValues(OpenApiSchema schema, IReadOnlyList<object?> allowedValues)
    {
        var nodes = new List<JsonNode>();
        foreach (var item in allowedValues)
        {
            if (item is not null && CreateScalarNode(item) is { } node)
            {
                nodes.Add(node);
            }
        }

        if (nodes.Count == 0)
        {
            return;
        }

        if (schema.Enum is not { Count: > 0 } existing)
        {
            schema.Enum = nodes;
            return;
        }

        var allowedSet = nodes.Select(node => node.ToJsonString()).ToHashSet(StringComparer.Ordinal);
        schema.Enum = existing.Where(node => allowedSet.Contains(node.ToJsonString())).ToList();
    }

    private static JsonValue? CreateScalarNode(object value) => value switch
    {
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        decimal amount => JsonValue.Create(amount),
        double number => JsonValue.Create(number),
        Guid id => JsonValue.Create(id.ToString("D")),
        Ulid id => JsonValue.Create(id.ToString()),
        _ => CreateIntegerNode(value),
    };

    private static JsonValue? CreateIntegerNode(object value) => value switch
    {
        byte or sbyte or short or ushort or int => JsonValue.Create(Convert.ToInt32(value, CultureInfo.InvariantCulture)),
        uint or long => JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture)),
        ulong number => JsonValue.Create(number),
        _ => null,
    };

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
}
