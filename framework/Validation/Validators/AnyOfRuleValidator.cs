using FluentValidation;
using FluentValidation.Results;
using FluentValidation.Validators;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Evaluates <see cref="AnyOfRule"/> inside <see cref="Validator{T}"/>, compiling every branch at compile time.</summary>
internal sealed class AnyOfRuleValidator<T, TProperty> : AsyncPropertyValidator<T, TProperty>, IPreflightInspectable
{
    private readonly InlineValidator<BranchBox>[] branchValidators;

    public AnyOfRuleValidator(
        AnyOfRule anyOf,
        string fieldKey,
        IReadOnlyDictionary<string, string> messages,
        IReadOnlyDictionary<string, string> attributes,
        Type? modelType = null)
    {
        ArgumentNullException.ThrowIfNull(anyOf);
        var rootType = modelType ?? (typeof(DynamicRuleEvaluator.IDynamicFieldBox).IsAssignableFrom(typeof(T)) ? null : typeof(T));
        branchValidators = new InlineValidator<BranchBox>[anyOf.Branches.Count];
        for (var i = 0; i < anyOf.Branches.Count; i++)
        {
            var branch = new InlineValidator<BranchBox>();
            var branchRules = anyOf.Branches[i];
            if (RuleCompiler.TryGetDynamicBail<BranchBox>(branchRules, out var bailActive))
            {
                var cachedBail = RuleCompiler.MemoizePerRun(bailActive);
                branch.When(cachedBail, () => RuleCompiler.Apply(
                    branch.RuleFor(static b => b.Value), branchRules, fieldKey, messages, attributes,
                    static (b, _) => b.Value, rootType, forceBail: true));
                branch.Unless(cachedBail, () => RuleCompiler.Apply(
                    branch.RuleFor(static b => b.Value), branchRules, fieldKey, messages, attributes,
                    static (b, _) => b.Value, rootType, forceBail: false));
            }
            else
            {
                RuleCompiler.Apply(
                    branch.RuleFor(static b => b.Value), branchRules, fieldKey, messages, attributes,
                    static (b, _) => b.Value, rootType);
            }

            branchValidators[i] = branch;
        }
    }

    public override string Name => "AnyOfValidator";

    public IEnumerable<IValidator> GetNestedValidators() => branchValidators;

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        var basePath = context.InstanceToValidate is DynamicRuleEvaluator.IBranchContext parentBranch
            ? parentBranch.PropertyPath
            : context.PropertyPath;
        var box = new BranchBox(context.InstanceToValidate, value, basePath);
        List<ValidationFailure>? firstFailures = null;

        foreach (var branch in branchValidators)
        {
            var result = await branch.ValidateAsync(box, cancellation).ConfigureAwait(false);
            if (result.IsValid)
            {
                return true;
            }

            firstFailures ??= result.Errors;
        }

        if (firstFailures is not null)
        {
            var nestedPrefix = basePath + ".";
            foreach (var failure in firstFailures)
            {
                var path = failure.PropertyName.StartsWith(nestedPrefix, StringComparison.Ordinal)
                    ? failure.PropertyName
                    : basePath;
                context.AddFailure(new ValidationFailure(path, failure.ErrorMessage));
                ValidationSetup.MarkFieldFailed(context, path);
            }
        }

        return true;
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, "PredicateValidator");

    private sealed class BranchBox(T parent, TProperty value, string propertyPath) : DynamicRuleEvaluator.IBranchContext
    {
        public object? Parent { get; } = parent;

        public string PropertyPath { get; } = propertyPath;

        public TProperty Value { get; } = value;
    }
}
