using FluentValidation;
using Larasharp.Framework.Validation.Rules;
using System.Collections;

namespace Larasharp.Framework.Validation;

/// <summary>Boxed dynamic field payload passed into compiled FluentValidation rules.</summary>
internal sealed class DynamicFieldBox(
    IReadOnlyDictionary<string, object?> data,
    object? value,
    bool present,
    IReadOnlyList<string> wildcardKeys,
    IServiceProvider? services,
    object? rootInstance,
    object? itemInstance) : DynamicRuleEvaluator.IDynamicFieldBox
{
    private static readonly HashSet<string> ContextualSizeRules = new(["min", "max", "size", "between"], StringComparer.Ordinal);

    public IReadOnlyDictionary<string, object?> Data { get; } = data;

    public IReadOnlyList<string> WildcardKeys { get; } = wildcardKeys;

    public IServiceProvider? Services { get; } = services;

    public object? RootInstance { get; } = rootInstance;

    public object? ItemInstance { get; } = itemInstance;

    public object? Value { get; } = value;

    public bool Present { get; } = present;

    public string? AsString => Value as string;

    public IFormFile? AsFile => Value as IFormFile;

    public IEnumerable? AsEnumerable => Value as IEnumerable;

    public static InlineValidator<DynamicFieldBox> BuildValidator(
        RuleDescriptor descriptor,
        object? value,
        string path,
        string pattern,
        string displayName,
        bool treatAsNumeric,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes)
    {
        var validator = new InlineValidator<DynamicFieldBox>();
        var mergedMessages = DynamicRuleEvaluator.ResolvePatternMessages(messages, path, pattern);
        var single = new[] { descriptor };
        var attrs = new Dictionary<string, string>(attributes, StringComparer.Ordinal) { [path] = displayName };
        var useNumeric = treatAsNumeric && IsNumericContextualRule(descriptor);

        if (ShouldUseFileRule(descriptor, value))
            RuleCompiler.Apply(validator.RuleFor(static b => b.AsFile), single, path, mergedMessages, attrs, static (b, _) => b.AsFile);
        else if (ShouldUseStringRule(descriptor, value, treatAsNumeric))
            RuleCompiler.Apply(validator.RuleFor(static b => b.AsString), single, path, mergedMessages, attrs, static (b, _) => b.AsString, treatAsNumericOverride: useNumeric);
        else if (ShouldUseEnumerableRule(descriptor, value))
            RuleCompiler.Apply(validator.RuleFor(static b => b.AsEnumerable), single, path, mergedMessages, attrs, static (b, _) => b.AsEnumerable);
        else
            RuleCompiler.Apply(validator.RuleFor(static b => b.Value), single, path, mergedMessages, attrs, static (b, _) => b.Value, treatAsNumericOverride: useNumeric);

        return validator;
    }

    private static bool IsNumericContextualRule(RuleDescriptor descriptor) =>
        descriptor is NamedRule n && (ContextualSizeRules.Contains(n.Name) || n.Name is "gt" or "gte" or "lt" or "lte");

    private static bool ShouldUseFileRule(RuleDescriptor descriptor, object? value) =>
        value is IFormFile && (DynamicRuleEvaluator.IsFileOnlyRule(descriptor) || (descriptor is NamedRule n && ContextualSizeRules.Contains(n.Name)));

    private static bool ShouldUseStringRule(RuleDescriptor descriptor, object? value, bool treatAsNumeric) =>
        value is string && (DynamicRuleEvaluator.IsStrictStringRule(descriptor)
            || DynamicRuleEvaluator.IsDateRule(descriptor)
            || (descriptor is NamedRule n && (n.Name is "numeric" or "integer" || (!treatAsNumeric && ContextualSizeRules.Contains(n.Name)))));

    private static bool ShouldUseEnumerableRule(RuleDescriptor descriptor, object? value) =>
        value is IEnumerable and not string
        && (descriptor is DistinctRule || (descriptor is NamedRule named && (ContextualSizeRules.Contains(named.Name) || named.Name == "distinct")));
}
