using FluentValidation;
using FluentValidation.Results;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Evaluates compiled item rules inside <see cref="CompiledValidator{T}.AddEachRule{TItem}"/> with per-item value access.</summary>
internal sealed class CollectionItemRuleValidator<T, TItem> : AsyncPropertyValidator<T, TItem>, IPreflightInspectable
{
    private readonly InlineValidator<ItemBox> itemValidator;

    public CollectionItemRuleValidator(
        RuleSpec spec,
        string fieldKey,
        string? prefixedFieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        bool stopOnFirstFailure)
    {
        ArgumentNullException.ThrowIfNull(spec);
        itemValidator = new InlineValidator<ItemBox>();
        if (stopOnFirstFailure)
        {
            itemValidator.ClassLevelCascadeMode = CascadeMode.Stop;
            itemValidator.RuleLevelCascadeMode = CascadeMode.Stop;
        }

        if (RuleCompiler.TryGetDynamicBail<ItemBox>(spec.Rules, out var bailActive))
        {
            var cachedBail = RuleCompiler.MemoizePerRun(bailActive);
            itemValidator.When(cachedBail, () => ApplyRules(spec, fieldKey, prefixedFieldKey, messages, attributes, forceBail: true, stopOnFirstFailure));
            itemValidator.Unless(cachedBail, () => ApplyRules(spec, fieldKey, prefixedFieldKey, messages, attributes, forceBail: false, stopOnFirstFailure));
            return;
        }

        ApplyRules(spec, fieldKey, prefixedFieldKey, messages, attributes, forceBail: false, stopOnFirstFailure);
    }

    public override string Name => "CollectionItemValidator";

    public bool AppliesUnconditionallyToItems => true;

    public IEnumerable<IValidator> GetNestedValidators() => [itemValidator];

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TItem value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        var basePath = context.InstanceToValidate is DynamicRuleEvaluator.IBranchContext parentBranch
            ? parentBranch.PropertyPath
            : context.PropertyPath;
        var box = new ItemBox(context.InstanceToValidate, value, basePath);
        var result = await itemValidator.ValidateAsync(box, cancellation).ConfigureAwait(false);
        if (result.IsValid)
        {
            return true;
        }

        var nestedPrefix = basePath + ".";
        foreach (var failure in result.Errors)
        {
            var path = failure.PropertyName.StartsWith(nestedPrefix, StringComparison.Ordinal)
                ? failure.PropertyName
                : basePath;
            context.AddFailure(new ValidationFailure(path, failure.ErrorMessage));
            ValidationSetup.MarkFieldFailed(context, path);
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, "PredicateValidator");

    private void ApplyRules(
        RuleSpec spec,
        string fieldKey,
        string? prefixedFieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        bool forceBail,
        bool stopOnFirstFailure) =>
        RuleCompiler.Apply(
            itemValidator.RuleFor(static b => b.Value),
            spec.Rules,
            fieldKey,
            messages,
            attributes,
            static (b, _) => b.Value,
            typeof(T),
            prefixedFieldKey,
            forceBail: forceBail,
            stopOnFirstFailure: stopOnFirstFailure);

    private sealed class ItemBox(T parent, TItem value, string propertyPath) : DynamicRuleEvaluator.IBranchContext
    {
        public object? Parent { get; } = parent;

        public string PropertyPath { get; } = propertyPath;

        public TItem Value { get; } = value;
    }
}
