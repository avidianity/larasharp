using FluentValidation;
using FluentValidation.Validators;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Executes <c>exists</c> and <c>unique</c> database checks via <see cref="IDatabaseRuleChecker"/>.</summary>
internal sealed class DatabaseExistenceValidator<T, TProperty>(
    string table,
    string column,
    bool expectExists,
    object? ignoreValue,
    string? ignoreColumn,
    IReadOnlyList<DatabaseRuleClause> clauses,
    string? connectionName,
    bool skipEmpty,
    Func<T, bool>? ulidActive = null) : AsyncPropertyValidator<T, TProperty>
{
    public override string Name => expectExists ? "ExistsValidator" : "UniqueValidator";

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value is string { Length: 0 }))
        {
            return true;
        }

        if (ValidationSetup.HasFieldFailed(context, context.PropertyPath))
        {
            return true;
        }

        if (!IsSupportedScalar(value))
        {
            return false;
        }

        var checker = ValidationSetup.ResolveService<IDatabaseRuleChecker>(context.InstanceToValidate)
            ?? throw new InvalidOperationException(
                $"Validation rule '{(expectExists ? "exists" : "unique")}' requires an '{nameof(IDatabaseRuleChecker)}' service to be registered.");

        var normalizeUlid = ulidActive?.Invoke(context.InstanceToValidate) == true;
        var query = new DatabaseRuleQuery(table, column, NormalizeUlidText(value, normalizeUlid), ResolveIgnoreValue(normalizeUlid), ignoreColumn, clauses, connectionName)
        {
            IsUnique = !expectExists,
        };
        var exists = await checker.ExistsAsync(query, cancellation).ConfigureAwait(false);
        return expectExists ? exists : !exists;
    }

    private object? ResolveIgnoreValue(bool normalizeUlid) =>
        normalizeUlid && string.Equals(ignoreColumn ?? "id", column, StringComparison.OrdinalIgnoreCase)
            ? NormalizeUlidText(ignoreValue, normalize: true)
            : ignoreValue;

    private static object? NormalizeUlidText(object? candidate, bool normalize) =>
        normalize && candidate is string text && Ulid.TryParse(text, out var parsed)
            ? parsed.ToString()
            : candidate;

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private static bool IsSupportedScalar(object value) => value switch
    {
        string text => !text.Contains('\0', StringComparison.Ordinal),
        char ch => ch != '\0',
        _ => IsSupportedNonTextScalar(value),
    };

    private static bool IsSupportedNonTextScalar(object value) =>
        value is decimal or Guid or Ulid or DateTime or DateTimeOffset or DateOnly or TimeOnly or Enum
        || value.GetType().IsPrimitive;
}
