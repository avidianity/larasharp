namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Executes raw SQL existence checks for <c>exists</c> and <c>unique</c> validation rules.</summary>
public interface IDatabaseRuleChecker
{
    /// <summary>Returns <see langword="true"/> when at least one row matches <paramref name="query"/>.</summary>
    ValueTask<bool> ExistsAsync(DatabaseRuleQuery query, CancellationToken cancellationToken = default);
}
