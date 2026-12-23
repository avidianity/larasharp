using FluentValidation;
using FluentValidation.Results;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using System.Collections;
using System.Globalization;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Evaluates <see cref="ForEachRule"/> against every element of an enumerable property.</summary>
internal sealed class ForEachRuleValidator<T, TProperty> : AsyncPropertyValidator<T, TProperty>, IPreflightInspectable
{
    private readonly IReadOnlyList<RuleDescriptor> itemRules;
    private readonly string fieldKey;
    private readonly IReadOnlyDictionary<string, string> messages;
    private readonly IReadOnlyDictionary<string, string> attributes;
    private readonly bool stopOnFirstFailure;

    public ForEachRuleValidator(
        ForEachRule forEach,
        string fieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        Type? modelType = null,
        bool stopOnFirstFailure = false)
    {
        ArgumentNullException.ThrowIfNull(forEach);
        itemRules = [.. forEach.ItemRules];
        this.fieldKey = fieldKey;
        this.messages = messages;
        this.attributes = attributes;
        this.stopOnFirstFailure = stopOnFirstFailure;
        var rootType = ResolveRootModelType(modelType);
        if (rootType is null)
        {
            RuleArgumentValidator.ValidateDescriptors(itemRules, $"{fieldKey}.*", modelType: null);
            return;
        }

        var itemType = FieldAccessor.TryGetSequenceElementType(typeof(TProperty), out var elem) ? elem : null;
        var primary = itemType == typeof(object) ? null : itemType ?? rootType;
        var secondary = itemType is null || itemType == typeof(object) ? null : rootType;
        RuleArgumentValidator.ValidateDescriptors(itemRules, $"{fieldKey}.*", primary, secondary, itemType);
    }

    public override string Name => "ForEachValidator";

    public IEnumerable<object> GetNestedDescriptors() => itemRules;

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null) return true;

        var basePath = context.InstanceToValidate is DynamicRuleEvaluator.IBranchContext branch
            ? branch.PropertyPath
            : context.PropertyPath;
        if (value is not IEnumerable items || value is string)
        {
            context.AddFailure(new ValidationFailure(basePath, $"The {context.DisplayName} field must be an array."));
            ValidationSetup.MarkFieldFailed(context, basePath);
            return true;
        }

        var index = 0;
        var rootData = ExtractData(context.InstanceToValidate);
        var rootInstance = ExtractRootInstance(context.InstanceToValidate);
        var services = ValidationSetup.CurrentServices ?? (context.InstanceToValidate is DynamicRuleEvaluator.IDynamicFieldBox box ? box.Services : null);
        var expanded = RuleCompiler.Expand(itemRules);

        foreach (var item in items)
        {
            var failed = await EvaluateItemAsync(context, basePath, index++, item, expanded, rootData, rootInstance, services, cancellation).ConfigureAwait(false);
            if (failed && stopOnFirstFailure)
            {
                break;
            }
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, "PredicateValidator");

    private async Task<bool> EvaluateItemAsync(
        ValidationContext<T> context,
        string basePath,
        int index,
        object? item,
        List<RuleDescriptor> expanded,
        IReadOnlyDictionary<string, object?> rootData,
        object? rootInstance,
        IServiceProvider? services,
        CancellationToken cancellation)
    {
        var wildcardKeys = new[] { index.ToString(CultureInfo.InvariantCulture) };
        if (DynamicRuleEvaluator.IsExcluded(expanded, rootData, wildcardKeys, rootInstance, itemInstance: item))
        {
            return false;
        }

        var itemErrors = await DynamicRuleEvaluator.EvaluateKeyedAsync(
            rootData, $"{basePath}.{index}", $"{fieldKey}.*", present: true, item, expanded, messages, attributes,
            wildcardKeys, stopOnFirstFailure, cancellation,
            services: services, rootInstance: rootInstance, itemInstance: item).ConfigureAwait(false);
        foreach (var (errPath, errMessage) in itemErrors)
        {
            context.AddFailure(new ValidationFailure(errPath, errMessage));
            ValidationSetup.MarkFieldFailed(context, errPath);
        }

        return itemErrors.Count > 0;
    }

    private static Type? ResolveRootModelType(Type? modelType)
    {
        if (modelType is not null) return modelType;
        return typeof(DynamicRuleEvaluator.IDynamicFieldBox).IsAssignableFrom(typeof(T))
            || typeof(DynamicRuleEvaluator.IBranchContext).IsAssignableFrom(typeof(T))
            ? null
            : typeof(T);
    }

    private static object? ExtractRootInstance(T instance) =>
        instance is DynamicRuleEvaluator.IDynamicFieldBox box ? box.RootInstance
        : instance is DynamicRuleEvaluator.IBranchContext branch ? branch.Parent
        : instance;

    private static IReadOnlyDictionary<string, object?> ExtractData(T instance) =>
        instance is DynamicRuleEvaluator.IDynamicFieldBox box
            ? box.Data
            : new Dictionary<string, object?>(StringComparer.Ordinal);
}
