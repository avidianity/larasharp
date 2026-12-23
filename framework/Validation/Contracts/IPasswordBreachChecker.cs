namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Counts how many times a password appears in known credential breach datasets.</summary>
public interface IPasswordBreachChecker
{
    /// <summary>Returns the breach occurrence count for <paramref name="password"/>.</summary>
    ValueTask<int> CountBreachesAsync(string password, CancellationToken cancellationToken = default);
}
