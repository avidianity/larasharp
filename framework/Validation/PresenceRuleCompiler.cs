using FluentValidation;
using Larasharp.Framework.Validation.Rules;
using Larasharp.Framework.Validation.Validators;

namespace Larasharp.Framework.Validation;

/// <summary>Compiles presence, conditional presence, prohibition, acceptance, and boolean rules.</summary>
internal static class PresenceRuleCompiler
{
    public static IRuleBuilderOptions<T, TProperty>? TryApply<T, TProperty>(
        IRuleBuilder<T, TProperty> rule,
        NamedRule descriptor) =>
        Dispatch<T, TProperty>.Handlers.TryGetValue(descriptor.Name, out var handler)
            ? handler(rule, descriptor)
            : null;

    private static bool IsStrict(NamedRule descriptor) =>
        descriptor.Arguments.Count > 0
        && string.Equals(descriptor.Arguments[0]?.ToString(), "strict", StringComparison.OrdinalIgnoreCase);

    private static Func<T, bool> FieldMatches<T>(NamedRule descriptor)
    {
        var field = descriptor.Arguments.Count > 0 ? descriptor.Arguments[0]?.ToString() ?? string.Empty : string.Empty;
        var expected = descriptor.Arguments.Skip(1).ToArray();
        return model => FieldAccessor.MatchesAnyValue(FieldAccessor.GetValue(model, field), expected);
    }

    private static Func<T, object?> SingleField<T>(NamedRule descriptor)
    {
        var field = descriptor.Arguments.Count > 0 ? descriptor.Arguments[0]?.ToString() ?? string.Empty : string.Empty;
        return model => FieldAccessor.GetValue(model, field);
    }

    private static Func<T, object?>[] FieldSelectors<T>(NamedRule descriptor) =>
        [.. descriptor.Arguments
            .Select(static arg => arg?.ToString())
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select<string?, Func<T, object?>>(name => model => FieldAccessor.GetValue(model, name!))];

    private static class Dispatch<T, TProperty>
    {
        public static readonly Dictionary<string, Func<IRuleBuilder<T, TProperty>, NamedRule, IRuleBuilderOptions<T, TProperty>>> Handlers = new(StringComparer.Ordinal)
        {
            ["required"] = static (r, _) => r.SetValidator(new RequiredValidator<T, TProperty>()),
            ["filled"] = static (r, _) => r.Filled(),
            ["present"] = static (r, _) => r.Present(),
            ["missing"] = static (r, _) => r.Missing(),
            ["prohibited"] = static (r, _) => r.Prohibited(),
            ["accepted"] = static (r, _) => r.Accepted(),
            ["declined"] = static (r, _) => r.Declined(),
            ["boolean"] = static (r, d) => r.BooleanValue(IsStrict(d)),
            ["required_if"] = static (r, d) => r.RequiredIf(FieldMatches<T>(d)),
            ["required_unless"] = static (r, d) => r.RequiredUnless(FieldMatches<T>(d)),
            ["required_with"] = static (r, d) => r.RequiredWith(FieldSelectors<T>(d)),
            ["required_with_all"] = static (r, d) => r.RequiredWithAll(FieldSelectors<T>(d)),
            ["required_without"] = static (r, d) => r.RequiredWithout(FieldSelectors<T>(d)),
            ["required_without_all"] = static (r, d) => r.RequiredWithoutAll(FieldSelectors<T>(d)),
            ["required_if_accepted"] = static (r, d) => r.RequiredIfAccepted(SingleField<T>(d)),
            ["required_if_declined"] = static (r, d) => r.RequiredIfDeclined(SingleField<T>(d)),
            ["present_if"] = static (r, d) => r.PresentIf(FieldMatches<T>(d)),
            ["present_unless"] = static (r, d) => r.PresentUnless(FieldMatches<T>(d)),
            ["present_with"] = static (r, d) => r.PresentWith(FieldSelectors<T>(d)),
            ["present_with_all"] = static (r, d) => r.PresentWithAll(FieldSelectors<T>(d)),
            ["missing_if"] = static (r, d) => r.MissingIf(FieldMatches<T>(d)),
            ["missing_unless"] = static (r, d) => r.MissingUnless(FieldMatches<T>(d)),
            ["missing_with"] = static (r, d) => r.MissingWith(FieldSelectors<T>(d)),
            ["missing_with_all"] = static (r, d) => r.MissingWithAll(FieldSelectors<T>(d)),
            ["prohibited_if"] = static (r, d) => r.ProhibitedIf(FieldMatches<T>(d)),
            ["prohibited_unless"] = static (r, d) => r.ProhibitedUnless(FieldMatches<T>(d)),
            ["prohibited_if_accepted"] = static (r, d) => r.ProhibitedIfAccepted(SingleField<T>(d)),
            ["prohibited_if_declined"] = static (r, d) => r.ProhibitedIfDeclined(SingleField<T>(d)),
            ["prohibits"] = static (r, d) => r.Prohibits(FieldSelectors<T>(d)),
            ["accepted_if"] = static (r, d) => r.AcceptedIf(FieldMatches<T>(d)),
            ["declined_if"] = static (r, d) => r.DeclinedIf(FieldMatches<T>(d)),
        };
    }
}
