namespace Larasharp.Framework.Validation.Rules;

/// <summary>Non-generic base descriptor for <see cref="EnumRule{TEnum}"/>.</summary>
public abstract class EnumRuleBase(Type enumType) : RuleDescriptor("enum")
{
    /// <summary>The target CLR enum type.</summary>
    public Type EnumType { get; } = enumType ?? throw new ArgumentNullException(nameof(enumType));

    /// <summary>Evaluates whether <paramref name="value"/> is an allowed enum member.</summary>
    public abstract bool IsAllowed(object? value);

    /// <summary>Returns an immutable snapshot of allowed enum wire names (snake_case, for OpenAPI projection).</summary>
    public abstract IReadOnlyList<string> GetAllowedNames();

    /// <summary>Returns an immutable snapshot of allowed underlying integer values (for integer-typed fields in OpenAPI).</summary>
    public abstract IReadOnlyList<object?> GetAllowedNumericValues();

    /// <summary>Creates an immutable predicate snapshot of the current <c>Only</c>/<c>Except</c> configuration.</summary>
    public abstract Func<object?, bool> SnapshotPredicate();
}
